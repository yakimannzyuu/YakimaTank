using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 手順ごとの行。どの欄も、利用者が操作したときだけ SerializedProperty に書く。
    /// 描くたびに値を書き戻すと、画面で表せない値（モデルを替えた後の旧参照など）が、開いただけで消える。
    /// </summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private static readonly Color ChangedColor = new Color(0.25f, 0.55f, 0.95f);
        private static readonly HashSet<string> PlayFields = new HashSet<string>(YakimaTankRuntimeValues.AllNames);

        private void DrawStep(SerializedObject serialized)
        {
            switch (step)
            {
                case YakimaTankSetupStep.Model:
                    DrawModelStep(serialized);
                    break;
                case YakimaTankSetupStep.Drive:
                    EditorGUILayout.LabelField("走行は Play 中に再適用でき、足回りは生成で反映します。", EditorStyles.wordWrappedMiniLabel);
                    DrawSections(serialized, step);
                    break;
                case YakimaTankSetupStep.Weapon:
                    EditorGUILayout.LabelField("Play 中に再適用できます。砲弾の寿命と装填の時間から決まる砲弾の数は、生成で反映します。", EditorStyles.wordWrappedMiniLabel);
                    DrawSections(serialized, step);
                    break;
                case YakimaTankSetupStep.Effects:
                    DrawEffectsStep(serialized);
                    break;
                case YakimaTankSetupStep.Output:
                    DrawOutputStep(serialized);
                    break;
                default:
                    EditorGUILayout.LabelField("Play 中に再適用できます。", EditorStyles.wordWrappedMiniLabel);
                    DrawSections(serialized, step);
                    break;
            }

            if (YakimaTankSettingsDefaults.IsAdjustable(step))
            {
                DrawReset(serialized);
            }
        }

        private void DrawReset(SerializedObject serialized)
        {
            EditorGUILayout.Space();
            int changed = YakimaTankSettingsDefaults.ChangedCount(serialized, step);
            using (new EditorGUI.DisabledScope(changed == 0))
            {
                if (GUILayout.Button(new GUIContent("この区分を既定に戻す", "この手順の数値だけを、新しく作った設定の値に戻します。参照と配置は変えません。Undo で戻せます。")))
                {
                    GUIUtility.keyboardControl = 0;
                    int count = YakimaTankSettingsDefaults.Reset(serialized, step);
                    _messages.Clear();
                    _messages.Add($"「{YakimaTankFieldLabels.StepTitle(step)}」の数値 {count} 項目を既定に戻しました。");
                }
            }
        }

        private static void DrawSections(SerializedObject serialized, YakimaTankSetupStep target)
        {
            foreach (IGrouping<string, YakimaTankFieldInfo> section in YakimaTankFieldLabels.In(target).GroupBy(field => field.Section))
            {
                DrawSection(serialized, section.Key, section);
            }
        }

        private static void DrawSection(SerializedObject serialized, string title, IEnumerable<YakimaTankFieldInfo> fields, bool compare = true)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            foreach (YakimaTankFieldInfo field in fields)
            {
                DrawField(serialized.FindProperty(field.Name), compare);
            }
        }

        /// <summary>Play 中に再適用できる値。設定ではなく作業値の複製を描くので、既定との差の印は付けない。</summary>
        private static void DrawPlayFields(SerializedObject working)
        {
            foreach (var section in YakimaTankFieldLabels.Fields
                .Where(field => PlayFields.Contains(field.Name))
                .GroupBy(field => (field.Step, field.Section)))
            {
                DrawSection(working, section.Key.Section, section, false);
            }
        }

        /// <summary>
        /// 1 項目の行。PropertyField を使わないのは、設定クラスの [Header] まで描き、画面の見出しと二重になるため。
        /// 新しい設定の値から変えた数値には、左に青い線を引き、既定の値を添える。
        /// </summary>
        private static void DrawField(SerializedProperty property, bool compare = true)
        {
            bool changed = compare && YakimaTankSettingsDefaults.IsChanged(property);
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                GUIContent label = YakimaTankFieldLabels.Content(property.propertyPath, property.tooltip);
                Rect rect = EditorGUILayout.GetControlRect(true, EditorGUI.GetPropertyHeight(property.propertyType, label));
                label = EditorGUI.BeginProperty(rect, label, property);
                DrawValue(rect, label, property);
                EditorGUI.EndProperty();
                if (changed)
                {
                    GUILayout.Label("既定 " + YakimaTankSettingsDefaults.Text(property.propertyPath), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    EditorGUI.DrawRect(new Rect(row.rect.x, row.rect.y, 2f, row.rect.height), ChangedColor);
                }
            }
        }

        private static void DrawValue(Rect rect, GUIContent label, SerializedProperty property)
        {
            if (property.propertyType == SerializedPropertyType.ObjectReference)
            {
                EditorGUI.ObjectField(rect, property, label);
                return;
            }

            EditorGUI.BeginChangeCheck();
            object value;
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float:
                    value = EditorGUI.FloatField(rect, label, property.floatValue);
                    break;
                case SerializedPropertyType.Boolean:
                    value = EditorGUI.Toggle(rect, label, property.boolValue);
                    break;
                case SerializedPropertyType.Vector3:
                    value = EditorGUI.Vector3Field(rect, label, property.vector3Value);
                    break;
                case SerializedPropertyType.String:
                    value = EditorGUI.TextField(rect, label, property.stringValue);
                    break;
                default:
                    EditorGUI.LabelField(rect, label, new GUIContent($"この画面では編集できません（{property.propertyType}）"));
                    value = null;
                    break;
            }

            if (EditorGUI.EndChangeCheck() && value != null)
            {
                property.boxedValue = value;
            }
        }

        private void DrawModelStep(SerializedObject serialized)
        {
            DrawSection(serialized, "モデル", YakimaTankFieldLabels.In(YakimaTankSetupStep.Model).Where(field => field.Section == "モデル"));

            var model = serialized.FindProperty(nameof(Settings.modelPrefab)).objectReferenceValue as GameObject;
            if (model == null)
            {
                EditorGUILayout.HelpBox("元のモデルを選ぶと、部位を選べます。", MessageType.Info);
                return;
            }

            Transform[] nodes = model.GetComponentsInChildren<Transform>(true);
            string[] paths = nodes.Select(node => node == model.transform ? "(ルート)" : YakimaTankModelPaths.GetPath(node, model.transform)).ToArray();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("必須の部位（モデルの階層から選ぶ）", EditorStyles.boldLabel);
            DrawReference(serialized.FindProperty(nameof(Settings.body)), nodes, paths);

            // 今の版の画面は固定 1 組（砲塔のリストの要素 0）だけを編集する。2 組目以降は Inspector で整理する。
            SerializedProperty turrets = serialized.FindProperty(nameof(Settings.turrets));
            DrawTurretReference(turrets, nameof(YakimaTankTurretEntry.turret), nodes, paths);
            DrawTurretReference(turrets, nameof(YakimaTankTurretEntry.barrel), nodes, paths);
            if (turrets.arraySize > 1)
            {
                EditorGUILayout.HelpBox($"砲塔が {turrets.arraySize} 組あります。ここで編集するのは 1 組目だけです。残す組は、設定アセットの Inspector で整理してください（自動では消しません）。", MessageType.Warning);
            }

            DrawReferenceList(serialized.FindProperty(nameof(Settings.leftWheels)), nodes, paths);
            DrawReferenceList(serialized.FindProperty(nameof(Settings.rightWheels)), nodes, paths);

            // モデルを入れたときには拾わず、押したときだけ拾う。セットアップ画面 SPEC の「候補は押したときだけ入る」
            // （0.1.0 からの「対応を自動で推測しない」）を守るため。
            if (GUILayout.Button($"左右の転輪を {YakimaTankWheelPicker.RootName} の階層から拾う"))
            {
                serialized.ApplyModifiedProperties();
                PickWheels();
                serialized.Update();
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("見た目の部位（任意）", EditorStyles.boldLabel);
            DrawReferenceList(serialized.FindProperty(nameof(Settings.leftExtraWheels)), nodes, paths);
            DrawReferenceList(serialized.FindProperty(nameof(Settings.rightExtraWheels)), nodes, paths);

            YakimaTankTrackTargetCandidate[] tracks = YakimaTankTrackClipSetup.Candidates(model);
            Object[] renderers = tracks.Select(track => (Object)track.Renderer).ToArray();
            string[] trackPaths = tracks.Select(track => track.BindingPath).ToArray();
            DrawReference(serialized.FindProperty(nameof(Settings.leftTrackTarget)), renderers, trackPaths, TrackTargetNone);
            DrawReference(serialized.FindProperty(nameof(Settings.rightTrackTarget)), renderers, trackPaths, TrackTargetNone);
        }

        private static bool DrawReference(SerializedProperty property, IReadOnlyList<Object> choices, IReadOnlyList<string> labels, string none = "(なし)")
        {
            var options = new YakimaTankReferenceChoices(property, choices, labels, none);
            return options.Assign(property, DrawChoices(YakimaTankFieldLabels.Content(ReferenceName(property), property.tooltip), options));
        }

        private static int DrawChoices(GUIContent label, YakimaTankReferenceChoices options)
        {
            Color before = GUI.color;
            if (options.IsUnresolved)
            {
                GUI.color = new Color(1f, 0.6f, 0.6f);
            }

            int selected = EditorGUILayout.Popup(label, options.Index, options.Options.Select(option => new GUIContent(option)).ToArray());
            GUI.color = before;
            return selected;
        }

        /// <summary>SerializedProperty の「leftWheels.Array.data[1]」を、診断や AI の連携と同じ「leftWheels[1]」にする。</summary>
        internal static string ReferenceName(SerializedProperty property)
        {
            return property.propertyPath.Replace(".Array.data[", "[");
        }

        /// <summary>砲塔のリストの要素 0 の欄。要素がなければ、選んだときに初めて作る。</summary>
        private static void DrawTurretReference(SerializedProperty turrets, string member, Transform[] nodes, string[] paths)
        {
            if (turrets.arraySize > 0)
            {
                DrawReference(turrets.GetArrayElementAtIndex(0).FindPropertyRelative(member), nodes, paths);
                return;
            }

            var options = new YakimaTankReferenceChoices(null, nodes, paths);
            string name = YakimaTankSetupValidator.ElementField(nameof(Settings.turrets), 0, member);
            SetFirstTurret(turrets, member, options.At(DrawChoices(YakimaTankFieldLabels.Content(name), options)));
        }

        internal static void SetFirstTurret(SerializedProperty turrets, string member, Object value)
        {
            if (turrets.arraySize == 0)
            {
                if (value == null)
                {
                    return;
                }

                turrets.arraySize = 1;
            }

            turrets.GetArrayElementAtIndex(0).FindPropertyRelative(member).objectReferenceValue = value;
        }

        private static void DrawReferenceList(SerializedProperty list, Transform[] nodes, string[] paths)
        {
            GUIContent title = YakimaTankFieldLabels.Content(list.propertyPath, list.tooltip);
            title.text += $"（{list.arraySize}）";
            EditorGUILayout.LabelField(title);
            using (new EditorGUI.IndentLevelScope())
            {
                for (int index = 0; index < list.arraySize; index++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        DrawReference(list.GetArrayElementAtIndex(index), nodes, paths);
                        if (GUILayout.Button("×", GUILayout.Width(24f)))
                        {
                            RemoveElement(list, index);
                            break;
                        }
                    }
                }

                if (GUILayout.Button("追加"))
                {
                    AddElement(list);
                }
            }
        }

        internal static void AddElement(SerializedProperty list)
        {
            // 増やした要素には最後の要素の写しが入るので、空にする。
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = null;
        }

        internal static void RemoveElement(SerializedProperty list, int index)
        {
            // 参照の入った要素は、1 回目の削除で空になるだけで残ることがある。
            int size = list.arraySize;
            list.DeleteArrayElementAtIndex(index);
            if (list.arraySize == size)
            {
                list.DeleteArrayElementAtIndex(index);
            }
        }

        private void PickWheels()
        {
            SettingsWriteResult result = YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), new SettingsRequest { PickWheels = true });
            _messages.Clear();
            _messages.AddRange(result.Errors.Select(error => "Error " + error));
            _messages.AddRange(result.Notes);
        }

        private void DrawEffectsStep(SerializedObject serialized)
        {
            EditorGUILayout.LabelField("数値は Play 中に再適用でき、音・クリップ・Prefab は生成で反映します。", EditorStyles.wordWrappedMiniLabel);
            foreach (IGrouping<string, YakimaTankFieldInfo> section in YakimaTankFieldLabels.In(YakimaTankSetupStep.Effects).GroupBy(field => field.Section))
            {
                if (section.Key == YakimaTankFieldLabels.TrackSection)
                {
                    DrawTrackClips(serialized);
                }
                else
                {
                    DrawSection(serialized, section.Key, section);
                }
            }

            EditorGUILayout.Space();
            if (GUILayout.Button("PENGIN の既定エフェクトで空欄を埋める"))
            {
                int filled = FillCombatEffectDefaults(serialized);
                if (filled > 0)
                {
                    serialized.ApplyModifiedProperties();
                    AssetDatabase.SaveAssetIfDirty(settings);
                }

                _messages.Clear();
                _messages.Add(filled > 0
                    ? $"PENGIN の既定エフェクトを {filled} 件割り当てました。"
                    : "PENGIN の既定エフェクトを割り当てられる空欄はありません。");
            }
        }

        private void DrawOutputStep(SerializedObject serialized)
        {
            DrawSections(serialized, YakimaTankSetupStep.Output);
            SerializedProperty output = serialized.FindProperty(nameof(Settings.outputPrefabPath));
            Object model = serialized.FindProperty(nameof(Settings.modelPrefab)).objectReferenceValue;
            if (string.IsNullOrEmpty(output.stringValue) && model != null && GUILayout.Button("出力先を既定にする"))
            {
                output.stringValue = $"Assets/YakimaTank Generated/{model.name}.prefab";
            }

            DrawRegistry();
        }
    }
}
