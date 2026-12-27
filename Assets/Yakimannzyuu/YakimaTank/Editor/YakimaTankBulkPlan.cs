using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    internal enum YakimaTankBulkState
    {
        /// <summary>空欄に、1 つに決まった候補を入れる。</summary>
        Assign,

        /// <summary>候補がないか 1 つに決まらず、人が選ぶ。</summary>
        Choose,

        /// <summary>もう値があるので変えない。</summary>
        Keep
    }

    /// <summary>一括反映の 1 欄。</summary>
    internal sealed class YakimaTankBulkItem
    {
        public string Field;
        public YakimaTankBulkState State;

        /// <summary>入れる部位。出力先の欄と、入れない欄では空。</summary>
        public IReadOnlyList<Transform> Parts = new Transform[0];

        /// <summary>画面に出す値（部位のパス・出力先）。</summary>
        public string Text = string.Empty;

        /// <summary>選んだ・決まらない理由。</summary>
        public string Reason = string.Empty;
    }

    /// <summary>
    /// 必須の部位（車体・砲塔 1 組・左右の転輪）と出力先のうち、空の欄へまとめて入れる案と、その反映（12-13 の SPEC の 1.2・1.3）。
    /// 案を作るだけでは何も書かない。反映は設定アセットの編集だけで、ファイルの保存・生成・配置はしない。
    /// </summary>
    internal sealed class YakimaTankBulkPlan
    {
        private const string LeftWheels = nameof(Settings.leftWheels);
        private const string RightWheels = nameof(Settings.rightWheels);
        private const string OutputField = nameof(Settings.outputPrefabPath);

        /// <summary>前後の差がこれ以下（m）の輪は、同じ位置とみなして並び順を決めない。</summary>
        private const float OrderTolerance = 1e-3f;

        private static readonly Regex LeftName = new Regex("left|左|(^|[^a-z])l([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RightName = new Regex("right|右|(^|[^a-z])r([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly List<YakimaTankBulkItem> _items = new List<YakimaTankBulkItem>();
        private readonly List<string> _problems = new List<string>();
        private readonly List<(YakimaTankPartInfo Info, string Reason)> _unused = new List<(YakimaTankPartInfo, string)>();
        private readonly GameObject _model;

        private YakimaTankBulkPlan(Settings settings)
        {
            Target = settings;
            _model = settings.modelPrefab;
        }

        /// <summary>案を反映する設定。</summary>
        internal Settings Target { get; }

        internal IReadOnlyList<YakimaTankBulkItem> Items => _items;

        /// <summary>欄ごとの選択では直らない、反映できない理由。</summary>
        internal IReadOnlyList<string> Problems => _problems;

        /// <summary>名前は転輪だが、どちらの列にも入れない部位と、その理由。</summary>
        internal IReadOnlyList<(YakimaTankPartInfo Info, string Reason)> Unused => _unused;

        /// <summary>空の出力先に入れるパス。出力先がもうあれば null。</summary>
        internal string Output { get; private set; }

        /// <summary>出力先が使われているときの、空いている別のパス。</summary>
        internal string FreeOutput { get; private set; }

        /// <summary>空欄のどれか 1 つでも決まらなければ、全体を反映しない。</summary>
        internal bool CanApply => _problems.Count == 0 && Assigned.Any() && _items.All(item => item.State != YakimaTankBulkState.Choose);

        private IEnumerable<YakimaTankBulkItem> Assigned => _items.Where(item => item.State == YakimaTankBulkState.Assign);

        internal YakimaTankBulkItem Find(string field)
        {
            return _items.FirstOrDefault(item => item.Field == field);
        }

        internal static string DefaultOutput(GameObject model)
        {
            return $"Assets/YakimaTank Generated/{model.name}.prefab";
        }

        /// <summary>一括反映で埋められる空欄があるか。</summary>
        internal static bool HasEmptyField(Settings settings)
        {
            int turrets = settings.turrets?.Length ?? 0;
            return IsEmpty(settings, nameof(Settings.body)) ||
                   turrets < 2 && (IsEmpty(settings, YakimaTankSetupValidator.TurretField) || IsEmpty(settings, YakimaTankSetupValidator.BarrelField)) ||
                   (settings.leftWheels?.Length ?? 0) == 0 || (settings.rightWheels?.Length ?? 0) == 0 ||
                   string.IsNullOrEmpty(settings.outputPrefabPath);
        }

        /// <summary>
        /// 今の設定とモデルから案を作る。output は空の出力先に入れたいパス（null なら既定）。
        /// parts は画面が調べてあるモデル。渡さなければモデルを調べ直す。
        /// </summary>
        internal static YakimaTankBulkPlan Create(Settings settings, string output = null, YakimaTankPartCandidates parts = null)
        {
            var plan = new YakimaTankBulkPlan(settings);
            if (plan._model == null || plan._model.transform.parent != null)
            {
                plan._problems.Add("元のモデルに、アセットのいちばん上の GameObject を選んでください。");
                return plan;
            }

            List<string> old = OldReferences(settings);
            if (old.Count > 0)
            {
                plan._problems.Add($"今のモデルにない部位を指す欄があります（{string.Join("・", old.Select(YakimaTankFieldLabels.Label))}）。先に選び直すか、外してください。");
                return plan;
            }

            parts = parts ?? new YakimaTankPartCandidates(plan._model, settings.modelRotation);
            plan.AddBodyAndTurret(parts);
            plan.AddWheels(parts);
            plan.AddOutput(output);
            if (plan._items.All(item => item.State != YakimaTankBulkState.Choose) && plan.Assigned.Any())
            {
                plan.AddValidationProblems();
            }

            return plan;
        }

        /// <summary>
        /// 案を設定に書く。書けたら null、書けなければ理由。書く直前に今の状態から案を作り直し、
        /// 画面に出した案と違えば何も書かない（見せていない値を入れないため）。
        /// </summary>
        internal static string Apply(YakimaTankBulkPlan shown)
        {
            Settings settings = shown.Target;
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                return unsupported;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return "Play 中は設定を変えられません。";
            }

            YakimaTankBulkPlan current = Create(settings, shown.Output);
            string changed = shown.ChangeFrom(current);
            if (changed != null)
            {
                return $"候補が変わりました（{changed}）。何も書いていません。確かめ直してください。";
            }

            if (!current.CanApply)
            {
                return "決まっていない欄か、問題のある欄があります。何も書いていません。";
            }

            string before = EditorJsonUtility.ToJson(settings);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("必須部位と出力先を反映");
            int group = Undo.GetCurrentGroup();
            string error;
            try
            {
                var serialized = new SerializedObject(settings);
                current.Write(serialized);
                serialized.ApplyModifiedProperties();
                error = current.IsWritten() ? null : "書いた値を読み返すと違っていました。";
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }

            if (error == null)
            {
                Undo.IncrementCurrentGroup();
                return null;
            }

            Undo.RevertAllDownToGroup(group);
            return error + (EditorJsonUtility.ToJson(settings) == before
                ? "設定は反映の前に戻しました。"
                : "設定を反映の前に戻せたか確かめられません。生成の前に、手順 1 と出力先を確かめてください。");
        }

        private void AddBodyAndTurret(YakimaTankPartCandidates parts)
        {
            Transform turret = Target.FirstTurret?.turret;
            Transform barrel = Target.FirstTurret?.barrel;

            // 2 組以上は、どの組を残すかを人が決める（Inspector で整理する）。ここでは触らない。
            if ((Target.turrets?.Length ?? 0) < 2)
            {
                Transform[] turrets = Options(parts, YakimaTankSetupValidator.TurretField, turret);
                Transform[] barrels = Options(parts, YakimaTankSetupValidator.BarrelField, barrel);
                var pairs = turrets.SelectMany(t => barrels.Where(b => b != t && b.IsChildOf(t)).Select(b => (Turret: t, Barrel: b))).ToArray();
                YakimaTankBulkItem turretItem = Single(YakimaTankSetupValidator.TurretField, turret, pairs.Select(pair => pair.Turret), "砲塔の下に砲身がある組");
                YakimaTankBulkItem barrelItem = Single(YakimaTankSetupValidator.BarrelField, barrel, pairs.Select(pair => pair.Barrel), "砲塔の下に砲身がある組");
                turret = turret != null ? turret : turretItem.Parts.FirstOrDefault();
                barrel = barrel != null ? barrel : barrelItem.Parts.FirstOrDefault();
                _items.Add(turretItem);
                _items.Add(barrelItem);
            }

            IEnumerable<Transform> bodies = Options(parts, nameof(Settings.body), Target.body)
                .Where(body => (turret == null || !body.IsChildOf(turret)) && YakimaTankBounds.TryGetOwnBounds(body, body, out _, turret, barrel));
            _items.Insert(0, Single(nameof(Settings.body), Target.body, bodies, "砲塔のほかにメッシュを持つ車体"));
        }

        private Transform[] Options(YakimaTankPartCandidates parts, string field, Transform current)
        {
            return current != null ? new[] { current } : parts.For(field, Target).Select(info => info.Part).ToArray();
        }

        private YakimaTankBulkItem Single(string field, Transform current, IEnumerable<Transform> options, string condition)
        {
            if (current != null)
            {
                return new YakimaTankBulkItem { Field = field, State = YakimaTankBulkState.Keep, Text = PathOf(current) };
            }

            Transform[] found = options.Distinct().ToArray();
            if (found.Length == 1)
            {
                return new YakimaTankBulkItem
                {
                    Field = field, State = YakimaTankBulkState.Assign, Parts = found, Text = PathOf(found[0]), Reason = $"{condition}が 1 つだけ"
                };
            }

            return new YakimaTankBulkItem
            {
                Field = field,
                State = YakimaTankBulkState.Choose,
                Reason = found.Length == 0
                    ? $"{condition}の候補がありません。階層から選んでください。"
                    : $"候補が {found.Length} 個あります：{string.Join("、", found.Select(PathOf))}"
            };
        }

        private void AddWheels(YakimaTankPartCandidates parts)
        {
            bool picked = YakimaTankWheelPicker.TryPick(_model.transform, out Transform[] left, out Transform[] right, out _);
            var excluded = new Dictionary<Transform, string>();
            _items.Add(Wheels(parts, LeftWheels, Target.leftWheels, picked ? left : null, excluded));
            _items.Add(Wheels(parts, RightWheels, Target.rightWheels, picked ? right : null, excluded));

            var used = new HashSet<Transform>(_items.SelectMany(item => item.Parts));
            foreach (YakimaTankPartInfo info in parts.Parts.Where(info => info.Kind == YakimaTankPartKind.RoadWheel && !used.Contains(info.Part)))
            {
                if (YakimaTankPartCandidates.AssignedFields(info.Part, Target).Count > 0)
                {
                    continue;
                }

                if (!excluded.TryGetValue(info.Part, out string reason))
                {
                    (bool isCandidate, string explained) = parts.Explain(info, info.Side == YakimaTankPartSide.Right ? RightWheels : LeftWheels, Target);
                    reason = info.Side == YakimaTankPartSide.Center ? "横位置が中央"
                        : isCandidate ? "この列には入れていない"
                        : explained;
                }

                _unused.Add((info, reason));
            }
        }

        private YakimaTankBulkItem Wheels(YakimaTankPartCandidates parts, string field, Transform[] current, Transform[] picked, IDictionary<Transform, string> excluded)
        {
            if (current != null && current.Length > 0)
            {
                return new YakimaTankBulkItem { Field = field, State = YakimaTankBulkState.Keep, Text = $"{current.Length} 個" };
            }

            IReadOnlyList<YakimaTankPartInfo> candidates = parts.For(field, Target);
            var accepted = new List<YakimaTankPartInfo>();
            foreach (YakimaTankPartInfo info in candidates)
            {
                string reason = ExclusionReason(info, candidates);
                if (reason == null)
                {
                    accepted.Add(info);
                }
                else
                {
                    excluded[info.Part] = reason;
                }
            }

            if (accepted.Count == 0)
            {
                return new YakimaTankBulkItem
                {
                    Field = field,
                    State = YakimaTankBulkState.Choose,
                    Reason = candidates.Count == 0
                        ? "候補がありません。階層から選んでください。"
                        : $"候補 {candidates.Count} 個は、どれも自動では決められません（理由は「使わない転輪の候補」）。"
                };
            }

            // WheelsRoot の階層から拾えたときは、その輪と並びだけを使う。拾った輪の一部が除かれたときに残りの候補で列を作ると、
            // WheelsRoot の外の予備輪などが転輪に混じるので、列ごと人に戻す。
            Transform[] wheels = accepted.Select(info => info.Part).ToArray();
            string order = "前から順";
            if (picked != null)
            {
                if (!picked.All(wheels.Contains))
                {
                    return new YakimaTankBulkItem
                    {
                        Field = field,
                        State = YakimaTankBulkState.Choose,
                        Reason = $"{YakimaTankWheelPicker.RootName} の階層の輪に、名前か位置の判定と合わない物があります（理由は「使わない転輪の候補」か「部位を確かめる」）。"
                    };
                }

                wheels = picked;
                order = $"{YakimaTankWheelPicker.RootName} の階層の順";
            }
            else if (accepted.Zip(accepted.Skip(1), (front, back) => front.Center.z - back.Center.z).Any(distance => distance <= OrderTolerance))
            {
                return new YakimaTankBulkItem
                {
                    Field = field,
                    State = YakimaTankBulkState.Choose,
                    Reason = $"候補 {accepted.Count} 個に、前後の位置が同じ輪があり、並び順が決まりません。"
                };
            }

            return new YakimaTankBulkItem
            {
                Field = field,
                State = YakimaTankBulkState.Assign,
                Parts = wheels,
                Text = $"{wheels.Length} 個（{string.Join("、", wheels.Select(PathOf))}）",
                Reason = order
            };
        }

        /// <summary>候補だが、まとめて入れると取り違え得る輪の理由。入れてよければ null。</summary>
        private string ExclusionReason(YakimaTankPartInfo info, IReadOnlyList<YakimaTankPartInfo> candidates)
        {
            Transform part = info.Part;
            if (part.parent != null && part.parent.Cast<Transform>().Count(sibling => sibling.name == part.name) > 1)
            {
                return "同じ名前の兄弟がある";
            }

            YakimaTankPartInfo related = candidates.FirstOrDefault(other => other != info && (other.Part.IsChildOf(part) || part.IsChildOf(other.Part)));
            if (related != null)
            {
                return $"親子の両方が候補になっている（{related.DisplayPath}）";
            }

            YakimaTankPartSide? named = NamedSide(part);
            return named != null && named != info.Side
                ? $"名前は「{YakimaTankPartCandidates.Text(named.Value)}」だが、横位置は「{YakimaTankPartCandidates.Text(info.Side)}」。モデルの向きの補正も確かめる"
                : null;
        }

        /// <summary>自分か、いちばん近い親の名前が示す左右。モデルのルートの名前は、車両全体の名前なので見ない。</summary>
        private YakimaTankPartSide? NamedSide(Transform part)
        {
            for (Transform current = part; current != null && current != _model.transform; current = current.parent)
            {
                bool left = LeftName.IsMatch(current.name);
                if (left != RightName.IsMatch(current.name))
                {
                    return left ? YakimaTankPartSide.Left : YakimaTankPartSide.Right;
                }
            }

            return null;
        }

        private void AddOutput(string output)
        {
            if (!string.IsNullOrEmpty(Target.outputPrefabPath))
            {
                _items.Add(new YakimaTankBulkItem { Field = OutputField, State = YakimaTankBulkState.Keep, Text = Target.outputPrefabPath });
                return;
            }

            Output = output ?? DefaultOutput(_model);
            string occupied = OccupiedReason(Output);
            _items.Add(new YakimaTankBulkItem
            {
                Field = OutputField,
                State = occupied == null ? YakimaTankBulkState.Assign : YakimaTankBulkState.Choose,
                Text = Output,
                Reason = occupied ?? "空いている出力先"
            });

            if (occupied != null)
            {
                string stem = DefaultOutput(_model);
                stem = stem.Substring(0, stem.Length - ".prefab".Length);
                FreeOutput = Enumerable.Range(1, 99).Select(number => number == 1 ? $"{stem}.prefab" : $"{stem} {number}.prefab")
                    .FirstOrDefault(path => OccupiedReason(path) == null);
            }
        }

        /// <summary>新しい出力先として使えない理由。このツールの生成物でも、この設定の物とは限らないので空きとみなさない。</summary>
        private string OccupiedReason(string path)
        {
            try
            {
                foreach (string target in new[] { path, YakimaTankTrackDisplay.ControllerPath(path) }.Where(target => !string.IsNullOrEmpty(target)))
                {
                    if (AssetDatabase.LoadMainAssetAtPath(target) != null || File.Exists(Path.GetFullPath(target)))
                    {
                        return $"{target} はもう使われています。別の出力先にしてください。";
                    }
                }
            }
            catch (Exception exception)
            {
                return $"出力先が空いているか確かめられません（{exception.Message}）。別の出力先にしてください。";
            }

            // まだ生成していない設定も、同じ出力先を予約している。後から生成した方が、もう一方の車両を上書きしかねない。
            string user = AssetDatabase.FindAssets("t:" + nameof(YakimaTankSetupSettingsV0_8))
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(asset =>
                {
                    var other = AssetDatabase.LoadAssetAtPath<Settings>(asset);
                    return other != null && other != Target && path.Length > 0 &&
                           string.Equals(other.outputPrefabPath, path, StringComparison.OrdinalIgnoreCase);
                });
            return user == null ? null : $"別の設定（{user}）が同じ出力先を使っています。別の出力先にしてください。";
        }

        /// <summary>複製に案を重ねて共通の検証に通す。反映しない欄に前からある Error は、部位の反映の妨げにしない。</summary>
        private void AddValidationProblems()
        {
            Settings copy = Object.Instantiate(Target);
            try
            {
                var serialized = new SerializedObject(copy);
                Write(serialized);
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var before = new HashSet<string>(YakimaTankSetupValidator.Validate(Target).Select(item => item.ToString()));
                var fields = new HashSet<string>(Assigned.Select(item => item.Field));
                _problems.AddRange(YakimaTankSetupValidator.Validate(copy)
                    .Where(item => item.Severity == SetupSeverity.Error && (fields.Contains(item.Field) || !before.Contains(item.ToString())))
                    .Select(item => string.IsNullOrEmpty(item.Field) ? item.Message : $"{YakimaTankFieldLabels.Label(item.Field)}: {item.Message}"));
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        private void Write(SerializedObject serialized)
        {
            foreach (YakimaTankBulkItem item in Assigned)
            {
                if (item.Field == OutputField)
                {
                    serialized.FindProperty(item.Field).stringValue = item.Text;
                    continue;
                }

                if (item.Field == LeftWheels || item.Field == RightWheels)
                {
                    SerializedProperty list = serialized.FindProperty(item.Field);
                    list.arraySize = item.Parts.Count;
                    for (int index = 0; index < item.Parts.Count; index++)
                    {
                        list.GetArrayElementAtIndex(index).objectReferenceValue = item.Parts[index];
                    }

                    continue;
                }

                SerializedProperty turrets = serialized.FindProperty(nameof(Settings.turrets));
                if (item.Field != nameof(Settings.body) && turrets.arraySize == 0)
                {
                    turrets.arraySize = 1;
                }

                serialized.FindProperty(item.Field.Replace("[", ".Array.data[")).objectReferenceValue = item.Parts[0];
            }
        }

        private bool IsWritten()
        {
            return Assigned.All(item =>
            {
                switch (item.Field)
                {
                    case OutputField: return Target.outputPrefabPath == item.Text;
                    case LeftWheels: return Target.leftWheels.SequenceEqual(item.Parts);
                    case RightWheels: return Target.rightWheels.SequenceEqual(item.Parts);
                    default: return YakimaTankPartFields.CurrentId(Target, item.Field) == item.Parts[0].GetInstanceID();
                }
            });
        }

        /// <summary>current と違う所。同じなら null。</summary>
        private string ChangeFrom(YakimaTankBulkPlan current)
        {
            if (_model != current._model)
            {
                return YakimaTankFieldLabels.Label(nameof(Settings.modelPrefab));
            }

            string[] fields = _items.Concat(current._items).Select(item => item.Field).Distinct()
                .Where(field => !IsSame(Find(field), current.Find(field)))
                .Select(YakimaTankFieldLabels.Label).ToArray();
            return fields.Length > 0 ? string.Join("・", fields)
                : _problems.SequenceEqual(current._problems) ? null
                : string.Join(" ", current._problems.DefaultIfEmpty("問題が解消しました"));
        }

        private static bool IsSame(YakimaTankBulkItem left, YakimaTankBulkItem right)
        {
            return left != null && right != null && left.State == right.State && left.Text == right.Text && left.Parts.SequenceEqual(right.Parts);
        }

        /// <summary>部位を指す欄のうち、今のモデルの外か、見つからない部位を指すもの。</summary>
        private static List<string> OldReferences(Settings settings)
        {
            var old = new List<string>();
            SerializedProperty property = new SerializedObject(settings).GetIterator();
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceInstanceIDValue == 0 ||
                    !property.type.EndsWith("Transform>") && !property.type.EndsWith("Renderer>"))
                {
                    continue;
                }

                var part = property.objectReferenceValue as Component;
                if (part == null || part.transform.root != settings.modelPrefab.transform)
                {
                    old.Add(YakimaTankPartFields.NameOf(property));
                }
            }

            return old;
        }

        private static bool IsEmpty(Settings settings, string field)
        {
            return YakimaTankPartFields.CurrentId(settings, field) == 0;
        }

        private string PathOf(Transform part)
        {
            string path = YakimaTankModelPaths.GetPath(part, _model.transform);
            return path.Length == 0 ? "(ルート)" : path;
        }
    }
}
