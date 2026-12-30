using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>名前から見た部位の区分。</summary>
    internal enum YakimaTankPartKind
    {
        None,
        Body,
        Turret,
        Barrel,
        RoadWheel,

        /// <summary>回すだけの輪（起動輪・誘導輪・上部転輪）。</summary>
        ExtraWheel
    }

    internal enum YakimaTankPartSide
    {
        Center,
        Left,
        Right
    }

    /// <summary>モデルの中の 1 つの部位を、割り当てによらずに見た結果。</summary>
    internal sealed class YakimaTankPartInfo
    {
        public Transform Part;

        /// <summary>モデルのルートからの完全な階層パス。ルート自身は空文字。</summary>
        public string Path;

        public YakimaTankPartKind Kind;
        public YakimaTankPartSide Side;

        /// <summary>自身か子孫にメッシュがある。</summary>
        public bool HasMesh;

        /// <summary>メッシュの範囲の中心（なければ Transform の位置）。向きを補正した車両のルートの座標。</summary>
        public Vector3 Center;

        /// <summary>画面に出すパス。</summary>
        public string DisplayPath => Path.Length == 0 ? "(ルート)" : Path;
    }

    /// <summary>
    /// 部位の欄ごとの候補と、候補に含めた・外した理由（セットアップ画面 SPEC の 1.4・6.2）。画面によらない計算だけを持ち、設定には書かない。
    /// モデルを調べるのは作るときの 1 回だけなので、モデルか向きの補正が変わったら作り直す。割り当ては尋ねるたびに見る。
    /// </summary>
    internal sealed class YakimaTankPartCandidates
    {
        /// <summary>中心線からの距離が、モデル全体の幅のこの割合以内なら「中央」。</summary>
        internal const float CenterRatio = 0.1f;

        // 座標変換の丸めで、ちょうど境にある部位が左右へ出ないようにする幅（モデル全体の幅に対する割合）。
        private const float CenterTolerance = 1e-5f;

        private static readonly string[] ExtraWheelWords = { "idler", "sprocket", "roller", "return" };
        private static readonly string[] RoadWheelWords = { "wheel", "road" };

        private readonly Dictionary<Transform, YakimaTankPartInfo> _byPart;

        internal YakimaTankPartCandidates(GameObject model, Vector3 rotation)
        {
            // 生成は、ルートの位置と回転の上から補正を掛ける。アセットのルートの親の座標に補正を掛ければ、同じ座標になる。
            ToVehicle = Matrix4x4.Rotate(Quaternion.Euler(rotation));
            Transform root = model.transform;
            Width = YakimaTankBounds.TryGetBounds(root, ToVehicle, out Bounds total) ? total.size.x : 0f;
            Parts = root.GetComponentsInChildren<Transform>(true).Select(part => Inspect(part, root)).ToArray();
            _byPart = Parts.ToDictionary(info => info.Part);
        }

        /// <summary>モデルの全階層（階層の順）。</summary>
        internal IReadOnlyList<YakimaTankPartInfo> Parts { get; }

        /// <summary>モデル全体の左右の長さ。メッシュがなければ 0。</summary>
        internal float Width { get; }

        /// <summary>モデルのアセットのワールドから、向きを補正した車両のルートの座標への変換。</summary>
        internal Matrix4x4 ToVehicle { get; }

        internal YakimaTankPartInfo Find(Transform part)
        {
            return part != null && _byPart.TryGetValue(part, out YakimaTankPartInfo info) ? info : null;
        }

        /// <summary>完全な階層パスの部位。空・ない・曖昧なパスは、近い部位で代用せずに理由を返す。</summary>
        internal bool TryFind(string path, out YakimaTankPartInfo info, out string error)
        {
            info = null;
            path = (path ?? string.Empty).Trim('\r', '\n');
            if (path.Length == 0)
            {
                // 空のパスはモデルのルートに解けてしまう。入力がないことと区別する。
                error = "階層パスを入力してください。";
                return false;
            }

            if (!YakimaTankModelPaths.TryResolve(Parts[0].Part, path, out Transform part, out error))
            {
                return false;
            }

            info = Find(part);
            return true;
        }

        /// <summary>field（例：leftWheels・leftWheels[1]・turrets[0].barrel）の候補。前（+Z）から順。</summary>
        internal IReadOnlyList<YakimaTankPartInfo> For(string field, Settings settings)
        {
            YakimaTankPartKind kind = Wanted(field).Kind;
            Dictionary<Transform, List<string>> assigned = Assignments(settings);
            return Parts.Where(info => info.Kind == kind && Judge(info, field, assigned).IsCandidate).OrderByDescending(info => info.Center.z).ToArray();
        }

        /// <summary>「候補から入れる」でまとめて足す部位と、足さない候補がある理由（なければ null）。</summary>
        internal (IReadOnlyList<YakimaTankPartInfo> Parts, string Note) ToAdd(string field, Settings settings)
        {
            IReadOnlyList<YakimaTankPartInfo> candidates = For(field, settings);
            YakimaTankPartInfo[] parts = candidates.Where(info => Overlapping(info, candidates) == null).ToArray();
            var notes = new List<string>();
            if (parts.Length < candidates.Count)
            {
                YakimaTankPartInfo first = candidates.First(info => Overlapping(info, candidates) != null);
                notes.Add($"親子の両方が候補の {candidates.Count - parts.Length} 個は、重なるので入れません（{first.DisplayPath} など）。「＋」でどちらかを選んでください。");
            }

            (YakimaTankPartKind kind, YakimaTankPartSide? side) = Wanted(field);
            Dictionary<Transform, List<string>> assigned = Assignments(settings);
            YakimaTankPartInfo[] held = Parts.Where(info => info.Kind == kind && (side == null || info.Side == side) && HasShape(info, kind) &&
                                                           !assigned.ContainsKey(info.Part) && AssignedParent(info.Part, field, assigned) != null).ToArray();
            if (held.Length > 0)
            {
                notes.Add($"ほかの {held.Length} 個は、親がもう入っているので候補にしません（{held[0].DisplayPath}：{AssignedParent(held[0].Part, field, assigned)}）。");
            }

            return (parts, notes.Count == 0 ? null : string.Join("\n", notes));
        }

        /// <summary>candidates の中で、info の親か子（祖先か子孫）にあたる部位。両方を入れると、同じ輪が重なる。</summary>
        internal static YakimaTankPartInfo Overlapping(YakimaTankPartInfo info, IReadOnlyList<YakimaTankPartInfo> candidates)
        {
            return candidates.FirstOrDefault(other => other != info && (other.Part.IsChildOf(info.Part) || info.Part.IsChildOf(other.Part)));
        }

        /// <summary>その欄の候補に含めるかと、その理由。</summary>
        internal (bool IsCandidate, string Reason) Explain(YakimaTankPartInfo info, string field, Settings settings)
        {
            return Judge(info, field, Assignments(settings));
        }

        /// <summary>部位を割り当てている欄の名前（例：leftWheels[0]）。</summary>
        internal static IReadOnlyList<string> AssignedFields(Transform part, Settings settings)
        {
            List<string> fields = Assignments(settings).TryGetValue(part, out List<string> found) ? found : new List<string>();

            // 履帯の対象と装甲は、車体や輪と同じ部位を指してよい。候補から外す割り当てには数えず、見せるだけにする。
            if (settings.leftTrackTarget != null && settings.leftTrackTarget.transform == part)
            {
                fields.Add(nameof(Settings.leftTrackTarget));
            }

            if (settings.rightTrackTarget != null && settings.rightTrackTarget.transform == part)
            {
                fields.Add(nameof(Settings.rightTrackTarget));
            }

            for (int index = 0; index < (settings.armorZones?.Length ?? 0); index++)
            {
                if (settings.armorZones[index]?.part == part)
                {
                    fields.Add(YakimaTankSetupValidator.ElementField(nameof(Settings.armorZones), index, nameof(YakimaTankArmorZone.part)));
                }
            }

            return fields;
        }

        private YakimaTankPartInfo Inspect(Transform part, Transform root)
        {
            bool hasMesh = YakimaTankBounds.TryGetBounds(part, ToVehicle, out Bounds bounds);
            Vector3 center = hasMesh ? bounds.center : ToVehicle.MultiplyPoint3x4(part.position);
            return new YakimaTankPartInfo
            {
                Part = part,
                Path = YakimaTankModelPaths.GetPath(part, root),
                Kind = YakimaTankWheelPicker.IsEndBone(part) ? YakimaTankPartKind.None : KindOf(part.name),
                Side = SideOf(center.x, Width),
                HasMesh = hasMesh,
                Center = center
            };
        }

        /// <summary>部位自身の名前だけで分ける。輪は §6.2 の語で先に分け、ほかは <see cref="YakimaTankModelInspector"/> に従う。</summary>
        internal static YakimaTankPartKind KindOf(string name)
        {
            if (YakimaTankWheelPicker.IsRoot(name))
            {
                return YakimaTankPartKind.None;
            }

            // 「IdlerWheel」のように両方の語を含む名前は、回すだけの輪。
            if (ContainsAny(name, ExtraWheelWords))
            {
                return YakimaTankPartKind.ExtraWheel;
            }

            if (ContainsAny(name, RoadWheelWords))
            {
                return YakimaTankPartKind.RoadWheel;
            }

            switch (YakimaTankModelInspector.Candidate(name))
            {
                case "body": return YakimaTankPartKind.Body;
                case "turret": return YakimaTankPartKind.Turret;
                case "barrel": return YakimaTankPartKind.Barrel;
                default: return YakimaTankPartKind.None;
            }
        }

        internal static YakimaTankPartSide SideOf(float x, float width)
        {
            if (width <= 0f || Mathf.Abs(x) <= width * (CenterRatio + CenterTolerance))
            {
                return YakimaTankPartSide.Center;
            }

            return x < 0f ? YakimaTankPartSide.Left : YakimaTankPartSide.Right;
        }

        internal static string Text(YakimaTankPartKind kind)
        {
            switch (kind)
            {
                case YakimaTankPartKind.Body: return "車体";
                case YakimaTankPartKind.Turret: return "砲塔";
                case YakimaTankPartKind.Barrel: return "砲身";
                case YakimaTankPartKind.RoadWheel: return "転輪";
                case YakimaTankPartKind.ExtraWheel: return "回すだけの輪";
                default: return "なし";
            }
        }

        internal static string Text(YakimaTankPartSide side)
        {
            switch (side)
            {
                case YakimaTankPartSide.Left: return "左";
                case YakimaTankPartSide.Right: return "右";
                default: return "中央";
            }
        }

        private static bool ContainsAny(string name, IEnumerable<string> words)
        {
            return words.Any(word => name.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>輪の欄に入れられる形がある。メッシュのない転輪は、名前だけでは空の目印と見分けられないので、輪の階層にあるときだけ認める。</summary>
        private static bool HasShape(YakimaTankPartInfo info, YakimaTankPartKind kind)
        {
            return info.HasMesh || kind == YakimaTankPartKind.RoadWheel && YakimaTankWheelPicker.IsWheel(info.Part);
        }

        /// <summary>
        /// 輪の欄に入っている親（祖先）があれば、その説明。車体や砲塔は、輪を子に持ってよいので数えない。
        /// target の欄の今の値も数えない。選べば置き換わるので、重ならないため。
        /// </summary>
        private static string AssignedParent(Transform part, string target, IReadOnlyDictionary<Transform, List<string>> assigned)
        {
            return AssignedWheel(target, assigned, wheel => part.IsChildOf(wheel) && part != wheel, "親");
        }

        private static string AssignedChild(Transform part, string target, IReadOnlyDictionary<Transform, List<string>> assigned)
        {
            return AssignedWheel(target, assigned, wheel => wheel.IsChildOf(part) && part != wheel, "子");
        }

        private static string AssignedWheel(string target, IReadOnlyDictionary<Transform, List<string>> assigned, System.Func<Transform, bool> isRelated, string relation)
        {
            foreach (KeyValuePair<Transform, List<string>> pair in assigned)
            {
                string field = pair.Value.FirstOrDefault(name => name.Contains("Wheels[") && name != target);
                if (field != null && isRelated(pair.Key))
                {
                    string path = YakimaTankModelPaths.GetPath(pair.Key, pair.Key.root);
                    return $"{relation}の「{(path.Length == 0 ? pair.Key.name : path)}」が輪の欄に入っている（{field}）";
                }
            }

            return null;
        }

        private static (bool IsCandidate, string Reason) Judge(YakimaTankPartInfo info, string field, IReadOnlyDictionary<Transform, List<string>> assigned)
        {
            (YakimaTankPartKind kind, YakimaTankPartSide? side) = Wanted(field);
            if (kind == YakimaTankPartKind.None)
            {
                return (false, "この欄には、名前からの候補を出しません。階層から選んでください。");
            }

            var reasons = new List<string>();
            bool isWheel = kind == YakimaTankPartKind.RoadWheel || kind == YakimaTankPartKind.ExtraWheel;
            if (isWheel && YakimaTankWheelPicker.IsRoot(info.Part.name))
            {
                reasons.Add("輪をまとめる親で、輪そのものではない");
            }
            else if (info.Kind != kind)
            {
                reasons.Add($"名前から見た区分が「{Text(kind)}」ではない（{Text(info.Kind)}）");
            }

            if (side != null && info.Side != side)
            {
                reasons.Add($"横位置が「{Text(side.Value)}」ではない（{Text(info.Side)}）");
            }

            if (!HasShape(info, kind))
            {
                reasons.Add("自身にも子孫にもメッシュがない" + (kind == YakimaTankPartKind.RoadWheel
                    ? $"（メッシュがなくても候補にするのは、{YakimaTankWheelPicker.LeftRootName}・{YakimaTankWheelPicker.RightRootName} の直下の、末端のボーンではない転輪の名前の部位と、" +
                      $"{YakimaTankWheelPicker.RootName} の左右のサスペンションの直下の、Wheel で始まる部位だけ）"
                    : string.Empty));
            }

            if (assigned.TryGetValue(info.Part, out List<string> fields))
            {
                reasons.Add($"もう入っている（{string.Join("・", fields)}）");
            }
            else if (isWheel && (AssignedParent(info.Part, field, assigned) ?? AssignedChild(info.Part, field, assigned)) is string nested)
            {
                reasons.Add(nested);
            }

            return reasons.Count > 0
                ? (false, string.Join("、", reasons))
                : (true, $"名前が「{Text(kind)}」{(side == null ? string.Empty : $"で、横位置が「{Text(side.Value)}」")}、{(info.HasMesh ? "メッシュがあり" : "メッシュはないが輪の階層にあり")}、どの欄にも入っていない");
        }

        private static (YakimaTankPartKind Kind, YakimaTankPartSide? Side) Wanted(string field)
        {
            if (field.StartsWith(nameof(Settings.turrets) + "["))
            {
                switch (field.Substring(field.LastIndexOf('.') + 1))
                {
                    case nameof(YakimaTankTurretEntry.turret): return (YakimaTankPartKind.Turret, null);
                    case nameof(YakimaTankTurretEntry.barrel): return (YakimaTankPartKind.Barrel, null);
                    default: return (YakimaTankPartKind.None, null);
                }
            }

            switch (field.Split('[')[0])
            {
                case nameof(Settings.body): return (YakimaTankPartKind.Body, null);
                case nameof(Settings.leftWheels): return (YakimaTankPartKind.RoadWheel, YakimaTankPartSide.Left);
                case nameof(Settings.rightWheels): return (YakimaTankPartKind.RoadWheel, YakimaTankPartSide.Right);
                case nameof(Settings.leftExtraWheels): return (YakimaTankPartKind.ExtraWheel, YakimaTankPartSide.Left);
                case nameof(Settings.rightExtraWheels): return (YakimaTankPartKind.ExtraWheel, YakimaTankPartSide.Right);
                default: return (YakimaTankPartKind.None, null);
            }
        }

        private static Dictionary<Transform, List<string>> Assignments(Settings settings)
        {
            var assigned = new Dictionary<Transform, List<string>>();
            void Add(Transform part, string field)
            {
                if (part == null)
                {
                    return;
                }

                if (!assigned.TryGetValue(part, out List<string> fields))
                {
                    assigned.Add(part, fields = new List<string>());
                }

                fields.Add(field);
            }

            void AddAll(Transform[] parts, string field)
            {
                for (int index = 0; index < (parts?.Length ?? 0); index++)
                {
                    Add(parts[index], $"{field}[{index}]");
                }
            }

            Add(settings.body, nameof(Settings.body));
            for (int index = 0; index < (settings.turrets?.Length ?? 0); index++)
            {
                YakimaTankTurretEntry entry = settings.turrets[index];
                Add(entry?.turret, YakimaTankSetupValidator.ElementField(nameof(Settings.turrets), index, nameof(YakimaTankTurretEntry.turret)));
                Add(entry?.barrel, YakimaTankSetupValidator.ElementField(nameof(Settings.turrets), index, nameof(YakimaTankTurretEntry.barrel)));
                Add(entry?.muzzle, YakimaTankSetupValidator.ElementField(nameof(Settings.turrets), index, nameof(YakimaTankTurretEntry.muzzle)));
            }

            AddAll(settings.leftWheels, nameof(Settings.leftWheels));
            AddAll(settings.rightWheels, nameof(Settings.rightWheels));
            AddAll(settings.leftExtraWheels, nameof(Settings.leftExtraWheels));
            AddAll(settings.rightExtraWheels, nameof(Settings.rightExtraWheels));
            return assigned;
        }
    }
}
