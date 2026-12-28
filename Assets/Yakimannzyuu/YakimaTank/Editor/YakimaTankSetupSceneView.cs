using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VRC.Udon;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>線を描く場所。</summary>
    internal enum YakimaTankSceneBasis
    {
        None,

        /// <summary>元のモデルから求めた仮の場所。実際の配置ではない。</summary>
        Preview,

        /// <summary>今の設定と出力が合っている、選んだ車両。</summary>
        Vehicle
    }

    /// <summary>描く線 1 つと、見せ方。</summary>
    internal readonly struct YakimaTankSceneLine : IEquatable<YakimaTankSceneLine>
    {
        internal readonly YakimaTankShapeLine Shape;

        /// <summary>選んでいる欄の形。太くして名前を添える。</summary>
        internal readonly bool Strong;

        /// <summary>候補か、まだ車両に適用していない値。</summary>
        internal readonly bool Dashed;

        internal YakimaTankSceneLine(YakimaTankShapeLine shape, bool strong, bool dashed)
        {
            Shape = shape;
            Strong = strong;
            Dashed = dashed;
        }

        public bool Equals(YakimaTankSceneLine other)
        {
            return ReferenceEquals(Shape, other.Shape) && Strong == other.Strong && Dashed == other.Dashed;
        }
    }

    /// <summary>
    /// Scene ビューに線を描く。何を描くか（形・場所・強調）は呼ぶ側が渡し、ここではメッシュ・設定・アセットを調べない。
    /// 描画だけのオブジェクトは作らず、操作も受け取らない（Scene の選択と視点の操作を奪わないため）。
    /// </summary>
    internal sealed class YakimaTankSetupSceneView
    {
        private const string EnabledPreference = "Yakimannzyuu.YakimaTank.Setup.SceneLines";

        /// <summary>仮の場所を、選んだ車両の横へ分けるときの間（m）。</summary>
        internal const float PreviewGap = 1f;

        private readonly Dictionary<Transform, Transform> _placed = new Dictionary<Transform, Transform>();
        private IReadOnlyList<YakimaTankSceneLine> _lines = new YakimaTankSceneLine[0];
        private YakimaTankVehicleShape _shape;
        private UdonBehaviour _vehicle;
        private Matrix4x4 _preview = Matrix4x4.identity;
        private int _version;

        /// <summary>Scene に線を出すか。人ごとの好みなので EditorPrefs に覚え、設定アセットには入れない。</summary>
        internal static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledPreference, true);
            set => EditorPrefs.SetBool(EnabledPreference, value);
        }

        internal YakimaTankSceneBasis Basis { get; private set; }

        internal IReadOnlyList<YakimaTankSceneLine> Lines => _lines;

        /// <summary>最後まで描いた回数（Scene ビューで本当に描けることを、テストで確かめる）。</summary>
        internal int Drawn { get; private set; }

        /// <summary>線の場所を車両にする。version は生成の記録を書いた回数（生成し直すと、車両の中の部位が作り直されるため）。</summary>
        internal void PlaceOnVehicle(YakimaTankVehicleShape shape, UdonBehaviour vehicle, int version)
        {
            if (_shape != shape || _vehicle != vehicle || _version != version || _placed.Values.Any(part => part == null))
            {
                _placed.Clear();
            }

            if (Basis != YakimaTankSceneBasis.Vehicle || _vehicle != vehicle)
            {
                SceneView.RepaintAll();
            }

            _shape = shape;
            _vehicle = vehicle;
            _version = version;
            Basis = YakimaTankSceneBasis.Vehicle;
        }

        internal void PlaceOnPreview(YakimaTankVehicleShape shape, Vector3 position, Quaternion rotation)
        {
            Matrix4x4 preview = Matrix4x4.TRS(position, rotation, Vector3.one);
            if (Basis != YakimaTankSceneBasis.Preview || _preview != preview)
            {
                SceneView.RepaintAll();
            }

            _shape = shape;
            _vehicle = null;
            _preview = preview;
            Basis = YakimaTankSceneBasis.Preview;
        }

        internal void Clear()
        {
            _placed.Clear();
            _shape = null;
            _vehicle = null;
            Basis = YakimaTankSceneBasis.None;
            Show(new YakimaTankSceneLine[0]);
        }

        /// <summary>描く線を入れ替える。変わったときだけ Scene ビューを描き直す。</summary>
        internal void Show(IReadOnlyList<YakimaTankSceneLine> lines)
        {
            if (!_lines.SequenceEqual(lines))
            {
                _lines = lines;
                SceneView.RepaintAll();
            }
        }

        /// <summary>
        /// 見えている欄と、選んでいる欄から、描く線を決める。selected が null なら、見えている欄の線を控えめに出す。
        /// selected が空間と対応しない欄（音量など）なら何も出さない。
        /// </summary>
        internal static List<YakimaTankSceneLine> Choose(YakimaTankVehicleShape shape, IEnumerable<string> visible, string selected)
        {
            if (selected == null)
            {
                return visible.SelectMany(shape.LinesFor).Distinct().Select(line => new YakimaTankSceneLine(line, false, false)).ToList();
            }

            IReadOnlyList<YakimaTankShapeLine> lines = shape.LinesFor(selected);
            return lines
                .Select(line => new YakimaTankSceneLine(line, line.Kind != YakimaTankShapeKind.Outline && (lines.Count == 1 || line.Row == selected), false))
                .ToList();
        }

        /// <summary>
        /// 仮の場所。配置予定の位置があればそこ、なければ pivot。シーンの車両と重なるときは、重なった車両の右の、どの車両とも重ならない所へ分ける。
        /// size と vehicles の Size は、水平に見た大きさ。
        /// </summary>
        internal static (Vector3 Position, Quaternion Rotation) PreviewPose(Settings settings, Vector3 pivot, float size, IReadOnlyList<(Vector3 Position, Quaternion Rotation, float Size)> vehicles)
        {
            bool planned = settings.hasPlacement && YakimaTankVehicleShape.IsFinite(settings.placementPosition) && YakimaTankVehicleShape.IsFinite(settings.placementRotation);
            Vector3 position = planned ? settings.placementPosition : pivot;
            Quaternion rotation = planned ? Quaternion.Euler(settings.placementRotation) : Quaternion.identity;
            float Distance((Vector3 Position, Quaternion Rotation, float Size) vehicle) => (size + vehicle.Size) * 0.5f + PreviewGap;
            bool Overlaps((Vector3 Position, Quaternion Rotation, float Size) vehicle, Vector3 at)
            {
                Vector3 offset = at - vehicle.Position;
                offset.y = 0f;
                return offset.magnitude < Distance(vehicle);
            }

            int first = vehicles.ToList().FindIndex(vehicle => Overlaps(vehicle, position));
            if (first < 0)
            {
                return (position, rotation);
            }

            // 1 台が塞ぐのは長さ step の 2 倍までなので、1 台につき 3 回ずらせば必ず空く。
            float step = vehicles.Max(Distance);
            Vector3 right = Vector3.ProjectOnPlane(vehicles[first].Rotation * Vector3.right, Vector3.up).normalized;
            if (right == Vector3.zero)
            {
                right = Vector3.right;
            }

            for (int count = 1; count <= vehicles.Count * 3 + 1; count++)
            {
                position = vehicles[first].Position + right * step * count;
                if (!vehicles.Any(vehicle => Overlaps(vehicle, position)))
                {
                    break;
                }
            }

            return (position, rotation);
        }

        /// <summary>線の座標からワールドへの変換。車両か、車両の中の部位が見つからなければ false（前の位置や原点に描かない）。</summary>
        internal bool TryGetMatrix(YakimaTankShapeLine line, out Matrix4x4 matrix)
        {
            matrix = _preview;
            if (Basis != YakimaTankSceneBasis.Vehicle)
            {
                return Basis == YakimaTankSceneBasis.Preview;
            }

            if (_vehicle == null)
            {
                return false;
            }

            matrix = _vehicle.transform.localToWorldMatrix;
            if (line.Part == null)
            {
                return true;
            }

            Transform part = PlacedPart(line.Part);
            if (part == null)
            {
                return false;
            }

            if (line.Kind == YakimaTankShapeKind.Seat)
            {
                Transform anchor = part.Find(YakimaTankSetupService.SeatAnchorName);
                if (anchor == null)
                {
                    return false;
                }

                matrix = Matrix4x4.TRS(anchor.position, anchor.rotation, Vector3.one) * Matrix4x4.Translate(-line.SeatBase);
                return true;
            }

            Matrix4x4 moved = part.localToWorldMatrix * line.ToPart;
            matrix = line.FollowsPositionOnly
                ? Matrix4x4.Translate(moved.MultiplyPoint3x4(line.Center) - matrix.MultiplyPoint3x4(line.Center)) * matrix
                : moved;
            return true;
        }

        /// <summary>元のモデルの部位と同じ、置いた車両の中の部位。階層をたどるのは初めてのときだけ。</summary>
        private Transform PlacedPart(Transform part)
        {
            if (!_placed.TryGetValue(part, out Transform same))
            {
                Transform model = _vehicle.transform.Find(YakimaTankSetupService.ModelName);
                same = model == null ? null : YakimaTankModelPaths.FindSame(part, _shape.ModelRoot, model);
                _placed.Add(part, same);
            }

            return same;
        }

        /// <summary>「表示位置へ移動」で視点を合わせる、モデル全体のワールドの範囲。</summary>
        internal bool TryGetWorldBounds(out Bounds bounds)
        {
            bounds = default;
            YakimaTankShapeLine outline = _shape?.Lines.FirstOrDefault(line => line.Kind == YakimaTankShapeKind.Outline);
            if (outline == null || !TryGetMatrix(outline, out Matrix4x4 matrix))
            {
                return false;
            }

            bounds = new Bounds(matrix.MultiplyPoint3x4(outline.Center), Vector3.zero);
            foreach ((Vector3 from, Vector3 to) in outline.Segments)
            {
                bounds.Encapsulate(matrix.MultiplyPoint3x4(from));
                bounds.Encapsulate(matrix.MultiplyPoint3x4(to));
            }

            return true;
        }

        internal void Draw()
        {
            // Prefab の編集画面では、シーンの座標の線が編集中の Prefab に重なる。
            if (Event.current.type != EventType.Repaint || _lines.Count == 0 || StageUtility.GetCurrentStageHandle() != StageUtility.GetMainStageHandle())
            {
                return;
            }

            CompareFunction depth = Handles.zTest;
            using (new Handles.DrawingScope(Handles.color, Matrix4x4.identity))
            {
                try
                {
                    Handles.zTest = CompareFunction.Always;
                    foreach (YakimaTankSceneLine line in _lines)
                    {
                        Draw(line);
                    }

                    Drawn++;
                }
                finally
                {
                    Handles.zTest = depth;
                }
            }
        }

        private void Draw(YakimaTankSceneLine line)
        {
            if (!TryGetMatrix(line.Shape, out Matrix4x4 matrix))
            {
                return;
            }

            Color color = ColorOf(line.Shape.Kind);
            color.a = line.Strong ? 1f : 0.55f;
            Handles.color = color;
            for (int index = 0; index < line.Shape.Segments.Count; index++)
            {
                (Vector3 from, Vector3 to) = line.Shape.Segments[index];
                Vector3 start = matrix.MultiplyPoint3x4(from);
                Vector3 end = matrix.MultiplyPoint3x4(to);
                if (line.Dashed)
                {
                    Handles.DrawDottedLine(start, end, 6f);
                }
                else if (line.Shape.Kind == YakimaTankShapeKind.ExtraWheel)
                {
                    // DrawDottedLine は太さを変えられない。選んだ輪は、円の線を 1 本おきに太く描いて点線に見せる。
                    if (!line.Strong)
                    {
                        Handles.DrawDottedLine(start, end, 2f);
                    }
                    else if (index % 2 == 0)
                    {
                        Handles.DrawLine(start, end, 3f);
                    }
                }
                else
                {
                    Handles.DrawLine(start, end, line.Strong ? 3f : 1f);
                }
            }

            if (line.Shape.Kind == YakimaTankShapeKind.Muzzle)
            {
                Vector3 position = matrix.MultiplyPoint3x4(line.Shape.Center);
                Handles.SphereHandleCap(0, position, Quaternion.identity, HandleUtility.GetHandleSize(position) * 0.08f, EventType.Repaint);
            }

            // 名前は選んだ形だけに出す。全部に出すと、輪の並ぶ所で重なって読めない。前の矢印は、向きの確認に要るので常に出す。
            if (line.Strong || line.Shape.Kind == YakimaTankShapeKind.Forward)
            {
                Handles.Label(matrix.MultiplyPoint3x4(line.Shape.Center), line.Shape.Label, EditorStyles.whiteLargeLabel);
            }
        }

        private static Color ColorOf(YakimaTankShapeKind kind)
        {
            switch (kind)
            {
                case YakimaTankShapeKind.Part:
                case YakimaTankShapeKind.Track: return new Color(1f, 0.55f, 0.1f);
                case YakimaTankShapeKind.Muzzle: return new Color(1f, 0.2f, 0.2f);
                case YakimaTankShapeKind.Wheel:
                case YakimaTankShapeKind.ExtraWheel:
                case YakimaTankShapeKind.Mount: return new Color(0.3f, 0.95f, 0.35f);
                case YakimaTankShapeKind.Seat: return new Color(1f, 0.9f, 0.2f);
                case YakimaTankShapeKind.Forward:
                case YakimaTankShapeKind.Turn: return new Color(0.3f, 0.75f, 1f);
                default: return new Color(0.8f, 0.8f, 0.8f);
            }
        }
    }
}
