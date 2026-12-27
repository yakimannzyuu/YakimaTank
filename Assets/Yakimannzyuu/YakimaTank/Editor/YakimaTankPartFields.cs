using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 部位の欄への書き込み。欄は画面の識別子（body・turrets[0].barrel・leftWheels[1]。leftWheels だけなら末尾に足す）で指す。
    /// Inspector と同じシリアライズ編集で書き、Undo 1 回で戻る。書けないときは何も変えず、理由を返す。
    /// </summary>
    internal static class YakimaTankPartFields
    {
        /// <summary>SerializedProperty の「leftWheels.Array.data[1]」を、診断や AI の連携と同じ「leftWheels[1]」にする。</summary>
        internal static string NameOf(SerializedProperty property)
        {
            return property.propertyPath.Replace(".Array.data[", "[");
        }

        /// <summary>
        /// 欄の今の参照の ID。一覧を開いたときに控え、選んだときに比べる。空・配列・ない欄は 0。
        /// 開いている間に配列が並べ替わると、同じ番号でも別の要素を置き換えてしまうため。
        /// </summary>
        internal static int CurrentId(Settings settings, string field)
        {
            SerializedProperty property = settings == null ? null : Find(new SerializedObject(settings), field);
            return property == null || property.isArray ? 0 : property.objectReferenceInstanceIDValue;
        }

        /// <summary>識別子の欄。なければ null。</summary>
        internal static SerializedProperty Find(SerializedObject serialized, string field)
        {
            return serialized.FindProperty(field.Replace("[", ".Array.data["));
        }

        /// <summary>
        /// 複数の欄を Undo 1 回でまとめて書く。書いた値を読み返して違うか、途中で例外が出れば、この編集だけを戻して理由を返す。
        /// 書けたら null。書いてよいかは、呼ぶ側が先に確かめる。
        /// </summary>
        internal static string Edit(Settings settings, string undoName, Action<SerializedObject> write, Func<bool> isWritten)
        {
            string before = EditorJsonUtility.ToJson(settings);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            int group = Undo.GetCurrentGroup();
            string error;
            try
            {
                var serialized = new SerializedObject(settings);
                write(serialized);
                serialized.ApplyModifiedProperties();
                error = isWritten() ? null : "書いた値を読み返すと違っていました。";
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

        /// <summary>配列の要素を 1 つ消し、後ろを詰める。</summary>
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

        /// <summary>書けたら null、書けなければ理由。</summary>
        internal static string Assign(Settings settings, string field, Transform part)
        {
            return Assign(settings, field, new[] { part });
        }

        /// <summary>parts を順に入れる。2 つ以上を入れられるのは配列の末尾だけ。</summary>
        internal static string Assign(Settings settings, string field, IReadOnlyList<Transform> parts)
        {
            // 選ぶ間に設定・モデル・配列が変わることがあるので、書く直前の値で確かめる。
            if (settings == null)
            {
                return "設定アセットがありません。";
            }

            GameObject model = settings.modelPrefab;
            if (model == null || parts.Count == 0 || parts.Any(part => part == null || part.root != model.transform))
            {
                return "選んだ部位が、今の元のモデルの中にありません。選び直してください。";
            }

            var serialized = new SerializedObject(settings);
            SerializedProperty property = Find(serialized, field);
            if (property == null && field == YakimaTankSetupValidator.TurretField)
            {
                // 固定 1 組の要素 0 は、最初の砲塔を選んだときに初めて作る。
                SerializedProperty turrets = serialized.FindProperty(nameof(Settings.turrets));
                turrets.arraySize = 1;
                property = turrets.GetArrayElementAtIndex(0).FindPropertyRelative(nameof(YakimaTankTurretEntry.turret));
            }

            if (property == null)
            {
                return $"{field} の欄がなくなっています。選び直してください。";
            }

            if (property.isArray)
            {
                foreach (Transform part in parts)
                {
                    property.arraySize++;
                    property.GetArrayElementAtIndex(property.arraySize - 1).objectReferenceValue = part;
                }
            }
            else
            {
                property.objectReferenceValue = parts[0];
            }

            serialized.ApplyModifiedProperties();
            return null;
        }

        /// <summary>
        /// 今の値を画面に出す文字と、その値が今のモデルで使えるか。使えない値は「なし」に見せない。
        /// 見せるだけで書かないので、開いただけでは旧参照が消えない。
        /// </summary>
        internal static (string Text, bool IsUnresolved) Describe(SerializedProperty property, GameObject model)
        {
            var part = property.objectReferenceValue as Transform;
            if (part == null)
            {
                return property.objectReferenceInstanceIDValue == 0 ? ("(なし)", false) : ("見つからない参照", true);
            }

            string path = YakimaTankModelPaths.GetPath(part, part.root);
            path = path.Length == 0 ? "(ルート)" : path;
            return model != null && part.root == model.transform
                ? (path, false)
                : ($"今のモデルにない参照：{part.root.name} の {path}", true);
        }
    }
}
