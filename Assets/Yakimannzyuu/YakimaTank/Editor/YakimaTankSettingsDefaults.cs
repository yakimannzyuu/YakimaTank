using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 新しく作った設定アセットの値との比較と、手順ごとの「既定に戻す」。数値（bool とベクトルを含む）だけを扱い、
    /// 参照・出力先・配置は数えず、戻さない。
    /// </summary>
    internal static class YakimaTankSettingsDefaults
    {
        private static Dictionary<string, object> _values;

        private static Dictionary<string, object> Values
        {
            get
            {
                if (_values != null)
                {
                    return _values;
                }

                // 比較用の設定を持ち続けると、スクリプトの再読み込みのたびに 1 つずつ残るので、値だけを写して捨てる。
                var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
                try
                {
                    _values = typeof(YakimaTankSetupSettingsV0_8).GetFields(BindingFlags.Public | BindingFlags.Instance)
                        .Where(field => field.FieldType == typeof(float) || field.FieldType == typeof(bool) || field.FieldType == typeof(Vector3))
                        .ToDictionary(field => field.Name, field => field.GetValue(settings));
                }
                finally
                {
                    Object.DestroyImmediate(settings);
                }

                return _values;
            }
        }

        /// <summary>変更の数と「既定に戻す」を出す手順（調整と詳細）。</summary>
        internal static bool IsAdjustable(YakimaTankSetupStep step)
        {
            return step != YakimaTankSetupStep.Model && step != YakimaTankSetupStep.Output;
        }

        internal static bool IsChanged(SerializedProperty property)
        {
            YakimaTankSetupStep? step = YakimaTankFieldLabels.StepOf(property.propertyPath);
            return step.HasValue && IsAdjustable(step.Value) &&
                Values.TryGetValue(property.propertyPath, out object value) && !value.Equals(property.boxedValue);
        }

        internal static int ChangedCount(SerializedObject settings, YakimaTankSetupStep step)
        {
            return YakimaTankFieldLabels.In(step).Count(field => IsChanged(settings.FindProperty(field.Name)));
        }

        internal static string Text(string name)
        {
            return Format(Values[name]);
        }

        /// <summary>画面に出す値の文字。</summary>
        internal static string Format(object shown)
        {
            switch (shown)
            {
                case bool flag: return flag ? "オン" : "オフ";
                case Vector3 vector: return $"({vector.x}, {vector.y}, {vector.z})";
                case var value: return value.ToString();
            }
        }

        /// <summary>手順の数値を既定に戻す。Undo 1 回で戻る。戻した項目の数を返す。</summary>
        internal static int Reset(SerializedObject settings, YakimaTankSetupStep step)
        {
            // ほかの編集を先に確定し、Undo の単位を分ける。
            settings.ApplyModifiedProperties();
            int count = 0;
            foreach (YakimaTankFieldInfo field in YakimaTankFieldLabels.In(step))
            {
                SerializedProperty property = settings.FindProperty(field.Name);
                if (IsChanged(property))
                {
                    property.boxedValue = Values[field.Name];
                    count++;
                }
            }

            if (count > 0)
            {
                Undo.IncrementCurrentGroup();
                settings.ApplyModifiedProperties();
                Undo.SetCurrentGroupName($"YakimaTank の「{YakimaTankFieldLabels.StepTitle(step)}」を既定に戻す");
            }

            return count;
        }
    }
}
