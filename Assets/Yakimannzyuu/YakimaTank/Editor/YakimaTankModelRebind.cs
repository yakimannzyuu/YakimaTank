using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    internal enum YakimaTankRebindState
    {
        /// <summary>同じパスの部位があり、矛盾もない。まとめて選んでよい。</summary>
        Match,

        /// <summary>同じパスの部位はあるが、別の部位を指し得る。1 件ずつ確かめて選ぶ。</summary>
        Review,

        /// <summary>同じパスの部位がないか、1 つに決まらない。階層から選ぶか、外す。</summary>
        Missing
    }

    /// <summary>今のモデルの外を指す参照 1 つと、今のモデルでの候補。</summary>
    internal sealed class YakimaTankRebindItem
    {
        private bool _hasPick;
        private Transform _picked;

        /// <summary>画面の識別子（例：leftWheels[1]・turrets[1].barrel・armorZones[0].part）。</summary>
        public string Field;

        public int OldId;

        /// <summary>旧参照が実際に属するモデルの名前。参照先が消えていれば null。</summary>
        public string OldModel;

        /// <summary>そのモデルの中の完全なパス。ルートは空文字、参照先が消えていれば null（ルートと取り違えない）。</summary>
        public string OldPath;

        /// <summary>SkinnedMeshRenderer を指す欄（履帯の対象）。</summary>
        public bool IsRenderer;

        /// <summary>今のモデルの、同じパスの部位。なければ null。</summary>
        public Transform Found;

        public YakimaTankRebindState State;
        public string Reason = string.Empty;

        /// <summary>メッシュの中心（なければ Transform の位置）。今の向きの補正を掛けた座標。</summary>
        public Vector3? OldCenter;
        public Vector3? NewCenter;

        /// <summary>反映の対象に選んだか。</summary>
        public bool Selected;

        public bool HasPick => _hasPick;

        /// <summary>反映で書く部位。人が選んだ部位が後で消えても、同じパスの候補には戻さない。</summary>
        public Transform Target => _hasPick ? _picked : Found;

        /// <summary>配列の輪。外すと要素ごと消える。</summary>
        public bool IsListElement => Field.EndsWith("]");

        /// <summary>結び直さずに外せる欄（輪の要素と、任意の砲口・履帯の対象）。</summary>
        public bool CanClear => IsListElement || IsRenderer || Field.EndsWith("." + nameof(YakimaTankTurretEntry.muzzle));

        internal void Pick(Transform part)
        {
            _hasPick = true;
            _picked = part;
            Selected = true;
        }
    }

    /// <summary>
    /// 元のモデルを替えた後の、参照の結び直しの計画と書き込み（12-11 の SPEC の 1.4、12-13 の SPEC の 1.4）。
    /// 今のモデルの外を指す参照を旧値として残したまま並べ、選んだ行だけを Undo 1 回で書く。計画を作る・選ぶだけでは設定に書かない。
    /// 参照のほか（数値・素材・配列の順・出力先・配置）には触らない。
    /// </summary>
    internal sealed class YakimaTankModelRebind
    {
        /// <summary>前後の差がこれ以下（m）の要素は、並びが入れ替わったとみなさない。</summary>
        private const float OrderTolerance = 1e-3f;

        private readonly List<YakimaTankRebindItem> _items = new List<YakimaTankRebindItem>();
        private readonly GameObject _model;

        private YakimaTankModelRebind(Settings settings)
        {
            Target = settings;
            _model = settings.modelPrefab;
        }

        internal Settings Target { get; }

        /// <summary>今のモデルの外を指す参照（設定の項目の順）。</summary>
        internal IReadOnlyList<YakimaTankRebindItem> Items => _items;

        internal int SelectedCount => _items.Count(item => item.Selected);

        internal YakimaTankRebindItem Find(string field)
        {
            return _items.FirstOrDefault(item => item.Field == field);
        }

        /// <summary>今のモデルの外か、見つからない部位を指す欄。空の欄は含めない。</summary>
        internal static IReadOnlyList<string> OldFields(Settings settings)
        {
            return OldReferences(settings).Select(YakimaTankPartFields.NameOf).ToArray();
        }

        /// <summary>旧参照が残っていて、生成してはいけない理由。なければ null。</summary>
        internal static string GenerationProblem(Settings settings)
        {
            IReadOnlyList<string> old = OldFields(settings);
            return old.Count == 0
                ? null
                : $"今のモデルにない部位を指す参照が {old.Count} 件残っています（{string.Join("・", old.Select(YakimaTankFieldLabels.Label))}）。手順 1 の「差し替えで確認する項目」で結び直すか、外してください。そこで外せない欄（装甲や 2 組目以降の砲塔など）が要らないときは、設定アセットの Inspector で消してください。";
        }

        /// <summary>parts は画面が調べてある今のモデル。渡さなければ調べ直す。</summary>
        internal static YakimaTankModelRebind Create(Settings settings, YakimaTankPartCandidates parts = null)
        {
            var plan = new YakimaTankModelRebind(settings);
            List<SerializedProperty> references = OldReferences(settings);
            if (references.Count == 0)
            {
                return plan;
            }

            parts = parts ?? new YakimaTankPartCandidates(plan._model, settings.modelRotation);

            // A から B への途中で C に替えると、行ごとに元のモデルが違う。行が実際に属するモデルで調べる。
            var oldModels = new Dictionary<Transform, YakimaTankPartCandidates>();
            var matches = new List<(YakimaTankRebindItem Item, YakimaTankPartInfo Old, YakimaTankPartInfo New, YakimaTankPartCandidates Model)>();
            foreach (SerializedProperty property in references)
            {
                var item = new YakimaTankRebindItem
                {
                    Field = YakimaTankPartFields.NameOf(property),
                    OldId = property.objectReferenceInstanceIDValue,
                    IsRenderer = property.type.EndsWith("Renderer>"),
                    State = YakimaTankRebindState.Missing
                };
                plan._items.Add(item);
                var part = property.objectReferenceValue as Component;
                if (part == null)
                {
                    item.Reason = "元の部位が消えているので、同じ場所を探せません。";
                    continue;
                }

                Transform root = part.transform.root;
                if (!oldModels.TryGetValue(root, out YakimaTankPartCandidates oldModel))
                {
                    oldModels.Add(root, oldModel = new YakimaTankPartCandidates(root.gameObject, settings.modelRotation));
                }

                YakimaTankPartInfo old = oldModel.Find(part.transform);
                item.OldModel = root.name;
                item.OldPath = old.Path;
                item.OldCenter = old.Center;
                if (!YakimaTankModelPaths.TryResolve(plan._model.transform, old.Path, out Transform found, out string error))
                {
                    item.Reason = error;
                    continue;
                }

                if (item.IsRenderer && found.GetComponent<SkinnedMeshRenderer>() == null)
                {
                    item.Reason = "同じパスの部位に SkinnedMeshRenderer がありません。";
                    continue;
                }

                YakimaTankPartInfo info = parts.Find(found);
                item.Found = found;
                item.NewCenter = info.Center;
                matches.Add((item, old, info, oldModel));
            }

            foreach ((YakimaTankRebindItem item, YakimaTankPartInfo old, YakimaTankPartInfo info, YakimaTankPartCandidates oldModel) in matches)
            {
                var reasons = new List<string>();
                if (HasSameNameSibling(old.Part) || HasSameNameSibling(info.Part))
                {
                    reasons.Add("同じ名前の兄弟がある（番号は並び順なので、別の部位を指し得る）");
                }

                if (old.Side != info.Side)
                {
                    reasons.Add($"左右が変わった（{YakimaTankPartCandidates.Text(old.Side)} → {YakimaTankPartCandidates.Text(info.Side)}）");
                }

                if (old.HasMesh && !info.HasMesh)
                {
                    reasons.Add("メッシュがなくなった");
                }

                if (plan.IsReordered(item, old, info, oldModel, parts))
                {
                    reasons.Add("前後の並びが変わった");
                }

                string[] shared = plan.SharedFields(item);
                if (shared.Length > 0)
                {
                    reasons.Add($"ほかの欄と同じ部位になる（{string.Join("・", shared.Select(YakimaTankFieldLabels.Label))}）");
                }

                item.State = reasons.Count == 0 ? YakimaTankRebindState.Match : YakimaTankRebindState.Review;
                item.Reason = reasons.Count == 0 ? "同じパス" : string.Join("、", reasons);
            }

            return plan;
        }

        /// <summary>行の選択先を、今のモデルの部位に決めて反映の対象にする。設定には書かない。決められなければ理由。</summary>
        internal string Pick(string field, Transform part)
        {
            YakimaTankRebindItem item = Find(field);
            if (item == null)
            {
                return $"{field} は、もう確認する項目にありません。";
            }

            if (part == null || part.root != _model.transform)
            {
                return "選んだ部位が、今の元のモデルの中にありません。選び直してください。";
            }

            if (item.IsRenderer && part.GetComponent<SkinnedMeshRenderer>() == null)
            {
                return "選んだ部位に SkinnedMeshRenderer がありません。";
            }

            item.Pick(part);
            return null;
        }

        /// <summary>一致候補だけをまとめて選ぶ。個別に確かめる行は選ばない。</summary>
        internal void SelectMatches()
        {
            foreach (YakimaTankRebindItem item in _items.Where(item => item.State == YakimaTankRebindState.Match))
            {
                item.Selected = true;
            }
        }

        /// <summary>選んだ行だけを書く。書けたら null、書けなければ理由（何も書かない）。</summary>
        internal static string Apply(YakimaTankModelRebind shown)
        {
            string stale = shown.StaleReason();
            if (stale != null)
            {
                return stale;
            }

            YakimaTankRebindItem[] chosen = shown._items.Where(item => item.Selected).ToArray();
            if (chosen.Length == 0)
            {
                return "反映する項目を選んでください。";
            }

            var values = new Dictionary<string, Object>();
            foreach (YakimaTankRebindItem item in chosen)
            {
                Object value = item.Target == null || item.Target.root != shown._model.transform ? null
                    : item.IsRenderer ? (Object)item.Target.GetComponent<SkinnedMeshRenderer>()
                    : item.Target;
                if (value == null)
                {
                    return $"{YakimaTankFieldLabels.Label(item.Field)} に選んだ部位が、今の元のモデルにありません。何も書いていません。選び直してください。";
                }

                values.Add(item.Field, value);
            }

            return YakimaTankPartFields.Edit(shown.Target, "モデルの差し替えで結び直し", serialized =>
            {
                foreach (KeyValuePair<string, Object> value in values)
                {
                    YakimaTankPartFields.Find(serialized, value.Key).objectReferenceValue = value.Value;
                }
            }, () => values.All(value => YakimaTankPartFields.CurrentId(shown.Target, value.Key) == value.Value.GetInstanceID()));
        }

        /// <summary>結び直さずに外す。輪は要素ごと消し、任意の欄は空にする。外せたら null。</summary>
        internal static string Clear(YakimaTankModelRebind shown, string field)
        {
            string stale = shown.StaleReason();
            if (stale != null)
            {
                return stale;
            }

            YakimaTankRebindItem item = shown.Find(field);
            if (item == null || !item.CanClear)
            {
                return $"{YakimaTankFieldLabels.Label(field)} は、ここでは外せません。";
            }

            if (!item.IsListElement)
            {
                return YakimaTankPartFields.Edit(shown.Target, "旧参照を外す",
                    serialized => YakimaTankPartFields.Find(serialized, field).objectReferenceInstanceIDValue = 0,
                    () => YakimaTankPartFields.CurrentId(shown.Target, field) == 0);
            }

            int bracket = field.LastIndexOf('[');
            string list = field.Substring(0, bracket);
            int index = int.Parse(field.Substring(bracket + 1, field.Length - bracket - 2));
            int size = new SerializedObject(shown.Target).FindProperty(list).arraySize;
            return YakimaTankPartFields.Edit(shown.Target, "旧参照を外す",
                serialized => YakimaTankPartFields.RemoveElement(serialized.FindProperty(list), index),
                () => new SerializedObject(shown.Target).FindProperty(list).arraySize == size - 1);
        }

        /// <summary>同じ設定・同じモデルで、旧参照と候補と位置がすべて同じか。選択の違いは見ない。</summary>
        internal bool IsSameAs(YakimaTankModelRebind other)
        {
            return Target == other.Target && _model == other._model && _items.Count == other._items.Count &&
                   _items.Zip(other._items, IsSame).All(same => same);
        }

        /// <summary>
        /// 見せた計画をもう使えない理由。使えれば null。外部の変更や Undo の後に、見せていない候補を書かないよう、
        /// 書く直前に今の状態から作り直して比べる。
        /// </summary>
        private string StaleReason()
        {
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(Target);
            if (unsupported != null)
            {
                return unsupported;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return "Play 中は設定を変えられません。";
            }

            return IsSameAs(Create(Target)) ? null : "設定かモデルが変わり、確認する項目が変わりました。何も書いていません。確かめ直してください。";
        }

        private static bool IsSame(YakimaTankRebindItem left, YakimaTankRebindItem right)
        {
            return left.Field == right.Field && left.OldId == right.OldId && left.OldModel == right.OldModel && left.OldPath == right.OldPath &&
                   left.Found == right.Found && left.State == right.State && left.Reason == right.Reason &&
                   left.OldCenter == right.OldCenter && left.NewCenter == right.NewCenter;
        }

        private static List<SerializedProperty> OldReferences(Settings settings)
        {
            var old = new List<SerializedProperty>();
            GameObject model = settings.modelPrefab;
            if (model == null || model.transform.parent != null)
            {
                return old;
            }

            SerializedProperty property = new SerializedObject(settings).GetIterator();
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceInstanceIDValue == 0 ||
                    !property.type.EndsWith("Transform>") && !property.type.EndsWith("Renderer>"))
                {
                    continue;
                }

                var part = property.objectReferenceValue as Component;
                if (part == null || part.transform.root != model.transform)
                {
                    old.Add(property.Copy());
                }
            }

            return old;
        }

        /// <summary>自分か祖先に、同じ名前の兄弟があるか。パスのどこかに番号が付く。</summary>
        private static bool HasSameNameSibling(Transform part)
        {
            for (Transform current = part; current.parent != null; current = current.parent)
            {
                if (current.parent.Cast<Transform>().Count(sibling => sibling.name == current.name) > 1)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 同じ配列のほかの要素（輪・砲塔の組・装甲）との前後が、この行の旧モデルと今のモデルで逆になるか。
        /// ほかの要素が結び直し済みか、別の旧モデルを指していても、同じパスで比べる。
        /// 比べないと、入れ替わった 2 輪の片方を直した時点で、残りが「一致」に見えてしまう。
        /// </summary>
        private bool IsReordered(YakimaTankRebindItem item, YakimaTankPartInfo old, YakimaTankPartInfo info, YakimaTankPartCandidates oldModel, YakimaTankPartCandidates parts)
        {
            int open = item.Field.LastIndexOf('[');
            if (open < 0)
            {
                return false;
            }

            string inElement = item.Field.Substring(item.Field.IndexOf(']', open) + 1).TrimStart('.');
            SerializedProperty list = new SerializedObject(Target).FindProperty(item.Field.Substring(0, open));
            for (int index = 0; index < list.arraySize; index++)
            {
                SerializedProperty element = list.GetArrayElementAtIndex(index);
                var other = (inElement.Length == 0 ? element : element.FindPropertyRelative(inElement)).objectReferenceValue as Transform;
                if (other == null)
                {
                    continue;
                }

                string path = YakimaTankModelPaths.GetPath(other, other.root);
                YakimaTankPartInfo otherOld = FindSame(oldModel, other, path);
                YakimaTankPartInfo otherNew = FindSame(parts, other, path);
                if (otherOld == null || otherNew == null)
                {
                    continue;
                }

                float before = old.Center.z - otherOld.Center.z;
                float after = info.Center.z - otherNew.Center.z;
                if (Mathf.Abs(before) > OrderTolerance && Mathf.Abs(after) > OrderTolerance && before > 0f != after > 0f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>部位そのものか、別のモデルの部位なら同じパスの部位。なければ null。</summary>
        private static YakimaTankPartInfo FindSame(YakimaTankPartCandidates model, Transform part, string path)
        {
            return model.Find(part) ??
                   (YakimaTankModelPaths.TryResolve(model.Parts[0].Part, path, out Transform same, out _) ? model.Find(same) : null);
        }

        /// <summary>候補を書くと同じ部位を指すことになる、ほかの欄。履帯の対象と装甲は、車体や輪と同じ部位を指してよい。</summary>
        private string[] SharedFields(YakimaTankRebindItem item)
        {
            if (!IsExclusive(item.Field))
            {
                return new string[0];
            }

            return YakimaTankPartCandidates.AssignedFields(item.Found, Target)
                .Concat(_items.Where(other => other != item && other.Found == item.Found).Select(other => other.Field))
                .Where(IsExclusive).Distinct().ToArray();
        }

        private static bool IsExclusive(string field)
        {
            return field != nameof(Settings.leftTrackTarget) && field != nameof(Settings.rightTrackTarget) &&
                   !field.StartsWith(nameof(Settings.armorZones) + "[");
        }
    }
}
