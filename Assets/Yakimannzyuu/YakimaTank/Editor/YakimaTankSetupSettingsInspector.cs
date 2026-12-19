using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 旧設定（設定版7以下）の Inspector。編集欄は出さず、新規作成への案内だけを出す（ADR 0011、リファクタ 2B）。
    /// 値は参照用に読み取り表示する。開くだけでは書き換えない。
    /// </summary>
    [CustomEditor(typeof(YakimaTankSetupSettings))]
    public sealed class YakimaTankSetupSettingsInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var legacy = (YakimaTankSetupSettings)target;
            EditorGUILayout.HelpBox(
                $"旧設定（設定版 {legacy.schemaVersion}）のため、この版の YakimaTank では編集・生成・配置・Play 保存はできません。" +
                "自動変換も行いません。新しい設定（設定版8）を作り、モデル対応と調整値を改めて入力してください。" +
                "旧設定の値は下に参照用に表示します（読み取り専用）。",
                MessageType.Warning);

            if (GUILayout.Button("新しい設定（設定版8）を作る"))
            {
                string path = EditorUtility.SaveFilePanelInProject(
                    "設定アセットを作る", "YakimaTankSetupV0_8", "asset", "保存先を選んでください");
                if (!string.IsNullOrEmpty(path))
                {
                    YakimaTankSetupSettingsV0_8 created = YakimaTankSetupWindow.CreateSettingsAsset(path);
                    Selection.activeObject = created;
                    EditorGUIUtility.PingObject(created);
                }
            }

            using (new EditorGUI.DisabledScope(true))
            {
                DrawDefaultInspector();
            }
        }
    }
}
