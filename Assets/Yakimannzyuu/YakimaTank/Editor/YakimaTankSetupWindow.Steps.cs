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

        private void DrawSections(SerializedObject serialized, YakimaTankSetupStep target)
        {
            foreach (IGrouping<string, YakimaTankFieldInfo> section in YakimaTankFieldLabels.In(target).GroupBy(field => field.Section))
            {
                DrawSection(serialized, section.Key, section);
            }
        }

        private void DrawSection(SerializedObject serialized, string title, IEnumerable<YakimaTankFieldInfo> fields, bool compare = true)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            foreach (YakimaTankFieldInfo field in fields)
            {
                DrawField(serialized.FindProperty(field.Name), compare);
            }
        }

        /// <summary>Play 中に再適用できる値。設定ではなく作業値の複製を描くので、既定との差の印は付けない。</summary>
        private void DrawPlayFields(SerializedObject working)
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
        private void DrawField(SerializedProperty property, bool compare = true)
        {
            bool changed = compare && YakimaTankSettingsDefaults.IsChanged(property);
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                if (compare)
                {
                    MarkRow(property.propertyPath, row.rect);
                }
                else
                {
                    RecordRow(property.propertyPath, row.rect);
                }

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

            // Play 中の作業値の行には出さない。診断は設定の値のもので、作業値の検証は Play の画面が受け持つ。
            if (compare)
            {
                DrawRowDiagnostics(property.propertyPath);
            }
        }

        private static void DrawValue(Rect rect, GUIContent label, SerializedProperty property)
        {
            // Vector3 は、名前を付けると先頭の部品にしか付かないので、x・y・z の欄に分けて付ける。
            if (property.propertyType != SerializedPropertyType.Vector3)
            {
                GUI.SetNextControlName(property.propertyPath);
            }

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
                    value = DrawVector3(rect, label, property.vector3Value, property.propertyPath);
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

        /// <summary>Vector3Field と同じ並びの x・y・z の欄。どの欄に入力しているかが分かるよう、それぞれに行の名前を付ける。</summary>
        private static Vector3 DrawVector3(Rect rect, GUIContent label, Vector3 value, string name)
        {
            const float gap = 4f;
            var line = new Rect(rect.x, rect.y, rect.width, EditorGUIUtility.singleLineHeight);
            Rect fields = EditorGUI.PrefixLabel(line, label);
            if (!EditorGUIUtility.wideMode)
            {
                fields = EditorGUI.IndentedRect(new Rect(rect.x, rect.yMax - line.height, rect.width, line.height));
            }

            float labelWidth = EditorGUIUtility.labelWidth;
            int indent = EditorGUI.indentLevel;
            EditorGUIUtility.labelWidth = 13f;
            EditorGUI.indentLevel = 0;
            float width = (fields.width - gap * 2f) / 3f;
            for (int axis = 0; axis < 3; axis++)
            {
                GUI.SetNextControlName(name);
                value[axis] = EditorGUI.FloatField(new Rect(fields.x + (width + gap) * axis, fields.y, width, fields.height), "XYZ".Substring(axis, 1), value[axis]);
            }

            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUI.indentLevel = indent;
            return value;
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
            var model = serialized.FindProperty(nameof(Settings.modelPrefab)).objectReferenceValue as GameObject;
            if (string.IsNullOrEmpty(output.stringValue) && model != null && GUILayout.Button("出力先を既定にする"))
            {
                output.stringValue = YakimaTankBulkPlan.DefaultOutput(model);
            }

            // 一覧は入力欄より下に置く。上で件数が変わると、入力中の出力先からフォーカスが外れる。
            DrawDiagnosticList();
            DrawOutputState();
            if (GUILayout.Button(new GUIContent("生成の予定を見る", "「生成」で作る・更新する・消すファイルを、何も書かずに下の帯へ出します。")))
            {
                serialized.ApplyModifiedProperties();
                ShowPlan();
            }

            DrawPlacementState();
            DrawRegistry();
        }
    }
}
