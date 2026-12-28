using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    internal enum YakimaTankShapeKind
    {
        /// <summary>モデル全体の範囲。</summary>
        Outline,

        /// <summary>車両の前。</summary>
        Forward,

        /// <summary>部位の範囲。範囲がなければ位置の十字。</summary>
        Part,
        Muzzle,

        /// <summary>静止したときの転輪。</summary>
        Wheel,

        /// <summary>見た目だけの、回すだけの輪。</summary>
        ExtraWheel,

        /// <summary>転輪の中心から、WheelCollider の取付点まで。</summary>
        Mount,
        BodyCollider,
        Seat,

        /// <summary>前進のときに輪が回る向き。</summary>
        Turn,
        Track
    }

    /// <summary>Scene に描く形 1 つ。座標はすべて、向きを補正した車両のルートの座標。</summary>
    internal sealed class YakimaTankShapeLine
    {
        internal YakimaTankShapeKind Kind;

        /// <summary>この形を決める欄の識別子（例：leftWheels[1]）。</summary>
        internal string Row;
        internal string Label;

        /// <summary>形の中心（座席は座る位置、砲口は砲口の位置、取付点の線は取付点）。</summary>
        internal Vector3 Center;

        /// <summary>輪の半径。輪でなければ 0。</summary>
        internal float Radius;

        /// <summary>座席の自動の位置（ずらす前）。座席でなければ使わない。</summary>
        internal Vector3 SeatBase;

        internal IReadOnlyList<(Vector3 From, Vector3 To)> Segments;

        /// <summary>置いた車両で一緒に動く、元のモデルの部位。null なら車両のルートに付く。</summary>
        internal Transform Part;

        /// <summary>車両の座標から Part の座標への変換。</summary>
        internal Matrix4x4 ToPart = Matrix4x4.identity;

        /// <summary>Part の位置だけに付いて行き、向きは車両に合わせる。輪は転がり続けるので、向きまで付けると円の面が回る。</summary>
        internal bool FollowsPositionOnly;
    }

    /// <summary>
    /// 設定と元のモデルから求めた、Scene に描く形（セットアップの Scene プレビュー SPEC の 1.5・1.6）。何も書かず、シーンにも触れない。
    /// 範囲・半径・取付点・車体の箱・砲口は、生成と同じ共通の計算（YakimaTankBounds・YakimaTankSetupMath・YakimaTankMuzzle）を呼ぶ。
    /// 求められない形は入れず、欄ごとの理由を残す（前の位置や原点に代わりの線を出さないため）。
    /// </summary>
    internal sealed class YakimaTankVehicleShape
    {
        private const int CircleSegments = 32;
        private const float CrossSize = 0.25f;

        // 生成が転輪の半径を 0 とみなす値と同じ。
        private const float MinRadius = 0.001f;
        private const float MinAxisLength = 1e-6f;

        private static readonly string[] WheelLists =
        {
            nameof(Settings.leftWheels), nameof(Settings.rightWheels), nameof(Settings.leftExtraWheels), nameof(Settings.rightExtraWheels)
        };

        /// <summary>形に使う設定の項目。モデルと向きの補正は、候補（YakimaTankPartCandidates）の作り直しで分かる。</summary>
        private static readonly string[] ShapeFields = WheelLists.Concat(new[]
        {
            nameof(Settings.body), nameof(Settings.turrets), nameof(Settings.wheelRadius), nameof(Settings.suspensionDistance), nameof(Settings.seatOffset),
            nameof(Settings.animateRoadWheels), nameof(Settings.leftWheelAxis), nameof(Settings.rightWheelAxis), nameof(Settings.invertLeftWheels), nameof(Settings.invertRightWheels),
            nameof(Settings.leftTrackTarget), nameof(Settings.rightTrackTarget), nameof(Settings.leftTrackClip), nameof(Settings.rightTrackClip)
        }).ToArray();

        private readonly List<YakimaTankShapeLine> _lines = new List<YakimaTankShapeLine>();
        private readonly Dictionary<string, string> _problems = new Dictionary<string, string>();
        private readonly Settings _settings;
        private readonly YakimaTankPartCandidates _parts;
        private readonly Matrix4x4 _toVehicle;

        internal YakimaTankVehicleShape(Settings settings, YakimaTankPartCandidates parts)
        {
            _settings = settings;
            _parts = parts;
            _toVehicle = parts.ToVehicle;
            AddModel();
            AddParts();
            AddWheels();
            AddSeat();
            AddTurns();
            AddTracks();
        }

        /// <summary>形に使う設定の値。同じなら、形を作り直さなくてよい。</summary>
        internal static string InputOf(Settings settings)
        {
            IReadOnlyDictionary<string, string> values = YakimaTankSetupService.SettingsFingerprint(settings);
            return string.Join("\n", ShapeFields.Select(field => values[field]));
        }

        internal IReadOnlyList<YakimaTankShapeLine> Lines => _lines;

        /// <summary>モデル全体の範囲。メッシュがなければ null。</summary>
        internal Bounds? Outline { get; private set; }

        /// <summary>元のモデルのルート。</summary>
        internal Transform ModelRoot => _parts.Parts[0].Part;

        /// <summary>その欄の形を求められない理由。なければ null。</summary>
        internal string ProblemOf(string row)
        {
            return row != null && _problems.TryGetValue(row, out string problem) ? problem : null;
        }

        /// <summary>その欄を選んだときに見せる形。空間と対応しない欄では空。</summary>
        internal IReadOnlyList<YakimaTankShapeLine> LinesFor(string row)
        {
            string list = (row ?? string.Empty).Split('[')[0];
            if (WheelLists.Contains(list))
            {
                // 1 つの輪でも同じ列を一緒に見せる。1 つだけでは、列の中の何番目かが分からない。
                return _lines.Where(line => IsWheel(line) && line.Row.StartsWith(list + "[", StringComparison.Ordinal)).ToArray();
            }

            if (row == nameof(Settings.body) || list == nameof(Settings.turrets))
            {
                return OfKind(YakimaTankShapeKind.Part, YakimaTankShapeKind.Muzzle).Where(line => line.Row == row).ToArray();
            }

            switch (row)
            {
                case nameof(Settings.modelPrefab):
                case nameof(Settings.modelRotation):
                    return OfKind(YakimaTankShapeKind.Outline, YakimaTankShapeKind.Forward);
                case nameof(Settings.wheelRadius):
                case nameof(Settings.suspensionDistance):
                    return OfKind(YakimaTankShapeKind.Wheel, YakimaTankShapeKind.Mount, YakimaTankShapeKind.BodyCollider);
                case nameof(Settings.seatOffset):
                    return OfKind(YakimaTankShapeKind.Seat);
                case nameof(Settings.animateRoadWheels):
                    return OfKind(YakimaTankShapeKind.Turn);
                case nameof(Settings.leftWheelAxis):
                case nameof(Settings.invertLeftWheels):
                    return OfKind(YakimaTankShapeKind.Turn).Where(line => line.Row.StartsWith("left", StringComparison.Ordinal)).ToArray();
                case nameof(Settings.rightWheelAxis):
                case nameof(Settings.invertRightWheels):
                    return OfKind(YakimaTankShapeKind.Turn).Where(line => line.Row.StartsWith("right", StringComparison.Ordinal)).ToArray();
                case nameof(Settings.leftTrackTarget):
                case nameof(Settings.leftTrackClip):
                case nameof(Settings.leftTrackCycleMeters):
                    return OfKind(YakimaTankShapeKind.Track).Where(line => line.Row == nameof(Settings.leftTrackTarget)).ToArray();
                case nameof(Settings.rightTrackTarget):
                case nameof(Settings.rightTrackClip):
                case nameof(Settings.rightTrackCycleMeters):
                    return OfKind(YakimaTankShapeKind.Track).Where(line => line.Row == nameof(Settings.rightTrackTarget)).ToArray();
                default:
                    return new YakimaTankShapeLine[0];
            }
        }

        /// <summary>まだ設定に入れていない候補の部位。今のモデルの外なら null。</summary>
        internal YakimaTankShapeLine Candidate(string row, Transform part)
        {
            return _parts.Find(part) == null ? null : PartLine(row, "候補 " + part.name, part);
        }

        /// <summary>座席の線。applied は、Play 中の車両が今使っているずらし。座席の自動の位置を求められなければ null。</summary>
        internal YakimaTankShapeLine SeatAt(Vector3 offset, string label)
        {
            YakimaTankShapeLine seat = _lines.FirstOrDefault(line => line.Kind == YakimaTankShapeKind.Seat);
            return seat == null || !IsFinite(offset) ? null : SeatLine(seat.SeatBase, offset, label, seat.Part);
        }

        private YakimaTankShapeLine[] OfKind(params YakimaTankShapeKind[] kinds)
        {
            return _lines.Where(line => kinds.Contains(line.Kind)).ToArray();
        }

        private static bool IsWheel(YakimaTankShapeLine line)
        {
            return line.Kind == YakimaTankShapeKind.Wheel || line.Kind == YakimaTankShapeKind.ExtraWheel;
        }

        private void AddModel()
        {
            if (!YakimaTankBounds.TryGetBounds(ModelRoot, _toVehicle, out Bounds bounds))
            {
                Fail("元のモデルにメッシュがないので、範囲を算出できません。", nameof(Settings.modelPrefab), nameof(Settings.modelRotation));
                return;
            }

            Outline = bounds;
            _lines.Add(new YakimaTankShapeLine
            {
                Kind = YakimaTankShapeKind.Outline, Row = nameof(Settings.modelPrefab), Label = "モデル", Center = bounds.center, Segments = Box(bounds)
            });

            // 床に近い高さに置く。中ほどに置くと、砲身や車体と重なって前後を読み取れない。
            var from = new Vector3(bounds.center.x, bounds.min.y, bounds.max.z);
            Vector3 to = from + Vector3.forward * Mathf.Max(bounds.size.z * 0.3f, CrossSize);
            _lines.Add(new YakimaTankShapeLine
            {
                Kind = YakimaTankShapeKind.Forward, Row = nameof(Settings.modelPrefab), Label = "前", Center = to, Segments = Arrow(from, to, Vector3.right)
            });
        }

        private void AddParts()
        {
            YakimaTankTurretEntry entry = _settings.FirstTurret;
            Transform turret = entry?.turret;
            Transform barrel = entry?.barrel;
            AddPart(nameof(Settings.body), "車体", _settings.body, turret, barrel);
            AddPart(YakimaTankSetupValidator.TurretField, "砲塔", turret, barrel);
            AddPart(YakimaTankSetupValidator.BarrelField, "砲身", barrel);

            string muzzleProblem = YakimaTankMuzzle.Problem(_settings);
            if (muzzleProblem != null)
            {
                Fail(muzzleProblem, YakimaTankSetupValidator.MuzzleField);
            }
            else if (_parts.Find(barrel) != null)
            {
                if (!YakimaTankMuzzle.TryLocate(barrel, entry.muzzle, _toVehicle, out Vector3 position, out _))
                {
                    Fail("砲身の下にメッシュも砲口の印もないので、砲口の位置を算出できません。", YakimaTankSetupValidator.MuzzleField);
                    return;
                }

                _lines.Add(Following(new YakimaTankShapeLine
                {
                    Kind = YakimaTankShapeKind.Muzzle, Row = YakimaTankSetupValidator.MuzzleField, Label = "砲口", Center = position, Segments = Cross(position, CrossSize * 0.5f)
                }, barrel));
            }
        }

        private void AddPart(string row, string label, Transform part, params Transform[] excluded)
        {
            if (CheckPart(row, part))
            {
                _lines.Add(PartLine(row, label, part, excluded));
            }
        }

        private YakimaTankShapeLine PartLine(string row, string label, Transform part, params Transform[] excluded)
        {
            bool found = YakimaTankBounds.TryGetOwnBounds(part, _toVehicle, out Bounds bounds, excluded);
            Vector3 center = found ? bounds.center : _toVehicle.MultiplyPoint3x4(part.position);
            return Following(new YakimaTankShapeLine
            {
                Kind = YakimaTankShapeKind.Part, Row = row, Label = label, Center = center, Segments = found ? Box(bounds) : Cross(center, CrossSize)
            }, part);
        }

        private void AddWheels()
        {
            bool validRadius = IsFinite(_settings.wheelRadius) && _settings.wheelRadius >= 0f;
            bool validSuspension = IsFinite(_settings.suspensionDistance) && _settings.suspensionDistance > 0f;
            if (!validRadius)
            {
                Fail("転輪の半径の入力を確認してください。", nameof(Settings.wheelRadius));
            }

            if (!validSuspension)
            {
                Fail("サスペンションの長さの入力を確認してください。", nameof(Settings.suspensionDistance));
            }

            var centers = new List<Vector3>();
            bool complete = validRadius;
            foreach ((string list, string side, Transform[] wheels) in new[]
                     {
                         (nameof(Settings.leftWheels), "左", _settings.leftWheels), (nameof(Settings.rightWheels), "右", _settings.rightWheels)
                     })
            {
                complete &= wheels != null && wheels.Length > 0;
                for (int index = 0; index < (wheels?.Length ?? 0); index++)
                {
                    string row = $"{list}[{index}]";
                    if (!validRadius || !CheckPart(row, wheels[index]) || !AddWheel(row, $"{side} {index + 1}", wheels[index], out Vector3 center))
                    {
                        complete = false;
                        continue;
                    }

                    centers.Add(center);
                    if (validSuspension)
                    {
                        Vector3 mount = YakimaTankSetupMath.WheelColliderPosition(center, _settings.suspensionDistance, YakimaTankSetupService.WheelTargetPosition);
                        _lines.Add(new YakimaTankShapeLine
                        {
                            Kind = YakimaTankShapeKind.Mount, Row = row, Label = "取付点", Center = mount,
                            Segments = new[] { (center, mount) }.Concat(Cross(mount, CrossSize * 0.25f)).ToArray()
                        });
                    }
                }
            }

            foreach ((string list, string side, Transform[] wheels) in new[]
                     {
                         (nameof(Settings.leftExtraWheels), "左", _settings.leftExtraWheels), (nameof(Settings.rightExtraWheels), "右", _settings.rightExtraWheels)
                     })
            {
                for (int index = 0; index < (wheels?.Length ?? 0); index++)
                {
                    string row = $"{list}[{index}]";
                    if (CheckPart(row, wheels[index]))
                    {
                        AddExtraWheel(row, $"表示用 {side} {index + 1}", wheels[index]);
                    }
                }
            }

            AddBodyCollider(centers, complete);
        }

        private bool AddWheel(string row, string label, Transform wheel, out Vector3 center)
        {
            bool found = YakimaTankBounds.TryGetBounds(wheel, _toVehicle, out Bounds bounds);
            bool isFixed = _settings.wheelRadius > 0f;
            center = found ? bounds.center : _toVehicle.MultiplyPoint3x4(wheel.position);
            float radius = isFixed ? _settings.wheelRadius : found ? YakimaTankSetupMath.WheelRadiusFromBounds(bounds) : 0f;
            if (radius <= MinRadius)
            {
                Fail("メッシュから半径を算出できません。転輪の半径を入力してください。", row);
                return false;
            }

            _lines.Add(WheelLine(YakimaTankShapeKind.Wheel, row, $"{label}（半径 {radius:0.###} m・{(isFixed ? "固定" : "自動")}）", wheel, center, radius));
            return true;
        }

        private void AddExtraWheel(string row, string label, Transform wheel)
        {
            float radius = YakimaTankBounds.TryGetBounds(wheel, _toVehicle, out Bounds bounds) ? YakimaTankSetupMath.WheelRadiusFromBounds(bounds) : 0f;
            if (radius <= 0f)
            {
                Fail("メッシュがないので、輪の半径を算出できません。", row);
                return;
            }

            _lines.Add(WheelLine(YakimaTankShapeKind.ExtraWheel, row, label, wheel, bounds.center, radius));
        }

        private YakimaTankShapeLine WheelLine(YakimaTankShapeKind kind, string row, string label, Transform wheel, Vector3 center, float radius)
        {
            return Following(new YakimaTankShapeLine
            {
                Kind = kind, Row = row, Label = label, Center = center, Radius = radius, FollowsPositionOnly = true,
                Segments = Arc(center, Vector3.right, Vector3.up * radius, 360f, CircleSegments)
            }, wheel);
        }

        /// <summary>車体の箱の底は全部の転輪の高さで決まるので、1 つでも求められなければ箱も求めない。</summary>
        private void AddBodyCollider(IReadOnlyCollection<Vector3> centers, bool complete)
        {
            YakimaTankTurretEntry entry = _settings.FirstTurret;
            if (!complete || _parts.Find(_settings.body) == null ||
                !YakimaTankBounds.TryGetOwnBounds(_settings.body, _toVehicle, out Bounds body, entry?.turret, entry?.barrel))
            {
                const string reason = "車体か転輪がそろっていないので、車体のコライダーの範囲を算出できません。";
                foreach (string row in new[] { nameof(Settings.wheelRadius), nameof(Settings.suspensionDistance) }.Where(row => ProblemOf(row) == null))
                {
                    Fail(reason, row);
                }

                return;
            }

            Bounds box = YakimaTankSetupMath.BodyColliderBounds(body, centers.Average(center => center.y));
            _lines.Add(new YakimaTankShapeLine
            {
                Kind = YakimaTankShapeKind.BodyCollider, Row = nameof(Settings.body), Label = "車体のコライダー", Center = box.center, Segments = Box(box)
            });
        }

        private void AddSeat()
        {
            Transform turret = _settings.FirstTurret?.turret;
            if (_parts.Find(turret) == null)
            {
                Fail("今のモデルの砲塔が決まっていないので、座席の位置を算出できません。手順 1 で砲塔を選んでください。", nameof(Settings.seatOffset));
                return;
            }

            if (!IsFinite(_settings.seatOffset))
            {
                Fail("座席のずらしの入力を確認してください。", nameof(Settings.seatOffset));
                return;
            }

            // 生成の座席の自動の位置と同じ：砲身を除く砲塔自身の範囲の、上の面の中央。範囲がなければ砲塔の原点。
            Vector3 top = YakimaTankBounds.TryGetOwnBounds(turret, _toVehicle, out Bounds bounds, _settings.FirstTurret.barrel)
                ? new Vector3(bounds.center.x, bounds.max.y, bounds.center.z)
                : _toVehicle.MultiplyPoint3x4(turret.position);
            _lines.Add(SeatLine(top, _settings.seatOffset, "座席", turret));
        }

        private YakimaTankShapeLine SeatLine(Vector3 top, Vector3 offset, string label, Transform turret)
        {
            Vector3 seat = top + offset;
            return Following(new YakimaTankShapeLine
            {
                Kind = YakimaTankShapeKind.Seat, Row = nameof(Settings.seatOffset), Label = label, Center = seat, SeatBase = top,
                Segments = Cross(seat, CrossSize).Concat(Arrow(seat, seat + Vector3.forward * CrossSize * 2f, Vector3.right)).Append((top, seat)).ToArray()
            }, turret);
        }

        private void AddTurns()
        {
            string[] leftRows = { nameof(Settings.leftWheelAxis), nameof(Settings.invertLeftWheels) };
            string[] rightRows = { nameof(Settings.rightWheelAxis), nameof(Settings.invertRightWheels) };
            if (!_settings.animateRoadWheels)
            {
                Fail("「輪を回す」がオフなので、輪は回りません。", leftRows.Concat(rightRows).Append(nameof(Settings.animateRoadWheels)).ToArray());
                return;
            }

            AddTurns("left", _settings.leftWheelAxis, _settings.invertLeftWheels, leftRows);
            AddTurns("right", _settings.rightWheelAxis, _settings.invertRightWheels, rightRows);
        }

        private void AddTurns(string side, Vector3 axis, bool invert, string[] rows)
        {
            if (!IsFinite(axis) || axis.magnitude <= MinAxisLength)
            {
                Fail("輪の軸の長さが 0 なので、輪は回りません。軸の入力を確認してください。", rows);
                return;
            }

            foreach (YakimaTankShapeLine wheel in _lines.Where(line => IsWheel(line) && line.Row.StartsWith(side, StringComparison.Ordinal)).ToArray())
            {
                // 演出の Udon は、輪の初期の向きにローカルの軸まわりの回転を掛ける（YakimaTankVehicleEffects.WheelRotation）。
                Vector3 turnAxis = TurnAxis(wheel.Part, axis);
                Vector3 start = Vector3.ProjectOnPlane(Vector3.up, turnAxis);
                if (start.magnitude < 0.01f)
                {
                    start = Vector3.ProjectOnPlane(Vector3.forward, turnAxis);
                }

                start = start.normalized * wheel.Radius * 0.7f;
                (Vector3 From, Vector3 To)[] arc = Arc(wheel.Center, turnAxis, start, invert ? -270f : 270f, CircleSegments / 2);
                (Vector3 From, Vector3 To) last = arc[arc.Length - 1];
                _lines.Add(Following(new YakimaTankShapeLine
                {
                    Kind = YakimaTankShapeKind.Turn, Row = wheel.Row, Label = "前進の向き", Center = wheel.Center, Radius = wheel.Radius, FollowsPositionOnly = true,
                    Segments = arc.Concat(Head(last.To, (last.To - last.From).normalized * wheel.Radius * 0.25f, (last.To - wheel.Center).normalized)).ToArray()
                }, wheel.Part));
            }
        }

        /// <summary>
        /// 車両の座標で見た、輪が正の角度で回る軸。回る面の 2 本の向きを親ごと移してから外積を取る。
        /// Transform.rotation で軸だけを移すと、左右を裏返した（負の拡大縮小の）親の下で、見た目と逆の向きになる。
        /// </summary>
        private Vector3 TurnAxis(Transform wheel, Vector3 axis)
        {
            Matrix4x4 parent = wheel.parent == null ? _toVehicle : _toVehicle * wheel.parent.localToWorldMatrix;
            Vector3 unit = axis.normalized;
            Vector3 from = Vector3.Cross(unit, Mathf.Abs(unit.x) < 0.7f ? Vector3.right : Vector3.up);
            Vector3 to = Vector3.Cross(unit, from);
            return Vector3.Cross(parent.MultiplyVector(wheel.localRotation * from), parent.MultiplyVector(wheel.localRotation * to)).normalized;
        }

        private void AddTracks()
        {
            (YakimaTankTrackDisplay.Side left, YakimaTankTrackDisplay.Side right) = YakimaTankTrackDisplay.ResolveInModel(_settings);
            AddTrack("左の履帯", _settings.leftTrackTarget, left, nameof(Settings.leftTrackTarget), nameof(Settings.leftTrackClip), nameof(Settings.leftTrackCycleMeters));
            AddTrack("右の履帯", _settings.rightTrackTarget, right, nameof(Settings.rightTrackTarget), nameof(Settings.rightTrackClip), nameof(Settings.rightTrackCycleMeters));
        }

        private void AddTrack(string label, SkinnedMeshRenderer target, YakimaTankTrackDisplay.Side resolved, params string[] rows)
        {
            if (resolved.Problem != null)
            {
                Fail(resolved.Problem, rows);
                return;
            }

            SkinnedMeshRenderer renderer = target != null ? target : resolved.Renderer;
            if (renderer == null)
            {
                Fail("履帯の対象もクリップもないので、動かす範囲はありません。", rows);
                return;
            }

            if (CheckPart(rows[0], renderer.transform))
            {
                YakimaTankShapeLine line = PartLine(rows[0], label, renderer.transform);
                line.Kind = YakimaTankShapeKind.Track;
                _lines.Add(line);
            }
        }

        /// <summary>今のモデルの部位なら true。前のモデルの部位を、新しいモデルの位置として描かないため。</summary>
        private bool CheckPart(string row, Transform part)
        {
            if (_parts.Find(part) != null)
            {
                return true;
            }

            Fail(part == null ? "部位が選ばれていないか、見つかりません。" : "今のモデルにない部位を指しています。手順 1 で選び直してください。", row);
            return false;
        }

        private void Fail(string reason, params string[] rows)
        {
            foreach (string row in rows)
            {
                _problems[row] = reason;
            }
        }

        private YakimaTankShapeLine Following(YakimaTankShapeLine line, Transform part)
        {
            line.Part = part;
            line.ToPart = (_toVehicle * part.localToWorldMatrix).inverse;
            return line;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        private static (Vector3 From, Vector3 To)[] Box(Bounds bounds)
        {
            var segments = new List<(Vector3, Vector3)>();
            Vector3 Corner(int index) => new Vector3(
                (index & 1) == 0 ? bounds.min.x : bounds.max.x, (index & 2) == 0 ? bounds.min.y : bounds.max.y, (index & 4) == 0 ? bounds.min.z : bounds.max.z);
            for (int from = 0; from < 8; from++)
            {
                foreach (int axis in new[] { 1, 2, 4 }.Where(axis => (from & axis) == 0))
                {
                    segments.Add((Corner(from), Corner(from | axis)));
                }
            }

            return segments.ToArray();
        }

        private static (Vector3 From, Vector3 To)[] Cross(Vector3 center, float size)
        {
            return new[] { Vector3.right, Vector3.up, Vector3.forward }.Select(axis => (center - axis * size, center + axis * size)).ToArray();
        }

        private static (Vector3 From, Vector3 To)[] Arrow(Vector3 from, Vector3 to, Vector3 side)
        {
            return Head(to, (to - from) * 0.3f, side).Prepend((from, to)).ToArray();
        }

        /// <summary>矢じり。direction の長さが、矢じりの長さになる。</summary>
        private static (Vector3 From, Vector3 To)[] Head(Vector3 tip, Vector3 direction, Vector3 side)
        {
            Vector3 spread = side * direction.magnitude * 0.6f;
            return new[] { (tip - direction + spread, tip), (tip - direction - spread, tip) };
        }

        private static (Vector3 From, Vector3 To)[] Arc(Vector3 center, Vector3 axis, Vector3 start, float degrees, int count)
        {
            Vector3 Point(int index) => center + Quaternion.AngleAxis(degrees * index / count, axis) * start;
            return Enumerable.Range(0, count).Select(index => (Point(index), Point(index + 1))).ToArray();
        }
    }
}
