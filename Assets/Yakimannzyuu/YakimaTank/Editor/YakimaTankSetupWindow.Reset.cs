using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>出力先が使用中の理由と、生成物のリセット。判定と削除は YakimaTankOutputOccupancy に任せる。</summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private YakimaTankOutputOccupancy _occupancy;

        // 調べたときの入力。全設定アセットを見るので、描くたびには調べない。
        private object _occupancyInput;

        /// <summary>手順 8 で見せている、出力先に残っている物。出力先が空なら null。</summary>
        internal YakimaTankOutputOccupancy Occupancy => _occupancy;

        /// <summary>調べ直しは Layout だけで行う。途中で行が増減すると、Layout と描画の数が合わなくなる。</summary>
        private void UpdateOccupancy()
        {
            if (step != YakimaTankSetupStep.Output || ShowsPlay || string.IsNullOrEmpty(settings.outputPrefabPath))
            {
                _occupancy = null;
                _occupancyInput = null;
                return;
            }

            var input = (settings, settings.outputPrefabPath, settings.modelPrefab, _outputVersion);
            if (input.Equals(_occupancyInput))
            {
                return;
            }

            _occupancyInput = input;
            _occupancy = YakimaTankOutputOccupancy.Evaluate(settings, settings.outputPrefabPath);
        }

        /// <summary>手順 8 の、出力先にある物。</summary>
        private void DrawOccupancy()
        {
            if (_occupancy == null || _occupancy.IsFree)
            {
                return;
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("出力先にある物", EditorStyles.boldLabel);
            bool blocked = !_occupancy.CanReset || _occupancy.Reservations.Count > 0;
            EditorGUILayout.HelpBox(_occupancy.Describe(), blocked ? MessageType.Warning : MessageType.None);
            DrawResetOutput(_occupancy);
        }

        /// <summary>手順 1 の候補と手順 8 で共通の、リセットのボタン。</summary>
        private void DrawResetOutput(YakimaTankOutputOccupancy shown)
        {
            if (shown == null || !shown.CanReset ||
                !GUILayout.Button(new GUIContent("生成物をリセット…", "出力 Prefab と履帯の表示用 Controller をごみ箱へ移します。先に対象を確かめます。設定の値は残ります。")))
            {
                return;
            }

            YakimaTankOutputOccupancy current = RefreshForReset(shown);
            if (current != null)
            {
                if (EditorUtility.DisplayDialog("生成物のリセット", current.Confirmation(), "ごみ箱へ移す", "取消"))
                {
                    ResetOutput(current);
                }
                else
                {
                    _messages.Clear();
                    _messages.Add("リセットを取り消しました。何も消していません。");
                }
            }

            // このイベントの残りを描くと、ダイアログの間に変わった行の数が Layout と合わなくなる。
            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// 確認に見せる内容。シーンの配置とほかの設定の変更は画面の控えに入らないので、押した時点で調べ直す。
        /// 消せなくなっていれば理由を出して null。
        /// </summary>
        internal YakimaTankOutputOccupancy RefreshForReset(YakimaTankOutputOccupancy shown)
        {
            YakimaTankOutputOccupancy current = YakimaTankOutputOccupancy.Evaluate(shown.Target, shown.OutputPath);
            if (current.CanReset)
            {
                return current;
            }

            ForgetInputs();
            _messages.Clear();
            _messages.Add("Error リセット：" + (current.IsFree ? "出力先はもう空いています。" : current.Describe()) + "\n何も消していません。");
            return null;
        }

        /// <summary>確認の後の、リセットの処理。</summary>
        internal void ResetOutput(YakimaTankOutputOccupancy shown)
        {
            YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(shown);
            ForgetInputs();
            _messages.Clear();
            if (!result.Succeeded)
            {
                _messages.Add("Error リセット：" + result.Error);
            }

            if (result.Removed.Count > 0)
            {
                _messages.Add("ごみ箱へ移しました：" + string.Join("、", result.Removed));
            }

            if (result.Succeeded)
            {
                _messages.Add($"出力先（{shown.OutputPath}）は空きました。設定の値と共用の材質は残しています。");
            }

            Repaint();
        }
    }
}
