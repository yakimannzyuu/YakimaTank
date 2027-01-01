using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>手順 1 の、必須の部位と出力先の一括反映。案の計算と書き込みは YakimaTankBulkPlan に任せる。</summary>
    public sealed partial class YakimaTankSetupWindow
    {
        // 候補を開いている設定。新しく作った設定は初めから開き、既存の設定は「空欄の候補を確認」を押したときだけ開く。
        [SerializeField] private Settings bulkSettings;

        private YakimaTankBulkPlan _bulk;
        private bool _bulkOffered;
        private bool _bulkUnusedOpen;

        // 案を作ったときの入力。変わったときだけ作り直す（全設定アセットの出力先を見るので、描くたびには作らない）。
        private string _bulkJson;
        private YakimaTankPartCandidates _bulkParts;

        // 利用者が案の中で変えた出力先。反映するまで設定には書かない。null なら既定。
        private string _bulkOutput;
        private (Settings Settings, GameObject Model) _bulkOutputOwner;

        internal YakimaTankBulkPlan Bulk => _bulk;

        private void OpenBulk(Settings target)
        {
            bulkSettings = target;
            _bulkOutput = null;
            _bulkJson = null;
        }

        // 出力先をふさぐファイルやほかの設定・元のモデルのアセット・クリップの中身・レイヤーは、この設定の値を変えずに変わる。
        internal void OnFocus()
        {
            TakeScene();
            ForgetInputs();
        }

        private void ForgetInputs()
        {
            _shapeInput = null;
            targets.MarkStale();
            _bulkJson = null;
            _rebindJson = null;
            _diagnosticsJson = null;
            _generateNoteInput = null;
            _occupancyInput = null;
            _trackTargetsStale = true;
        }

        internal void OnProjectChange()
        {
            ForgetInputs();
            Repaint();
        }

        /// <summary>案の作り直しは Layout だけで行う。途中で行が増減すると、Layout と描画の数が合わなくなる。</summary>
        private void UpdateBulk()
        {
            // 旧参照があれば、差し替えの確認を先に済ませる（残っている間は、一括反映の案も作れない）。
            bool empty = _rebind == null && YakimaTankBulkPlan.HasEmptyField(settings);
            _bulkOffered = empty && bulkSettings != settings;
            if (!empty || _bulkOffered)
            {
                _bulk = null;
                return;
            }

            if (_bulkOutputOwner != (settings, settings.modelPrefab))
            {
                _bulkOutputOwner = (settings, settings.modelPrefab);
                _bulkOutput = null;
                _bulkJson = null;
            }

            string json = EditorJsonUtility.ToJson(settings);
            if (_bulk != null && _bulkJson == json && _bulkParts == _parts)
            {
                return;
            }

            _bulk = YakimaTankBulkPlan.Create(settings, _bulkOutput, _parts);
            _bulkJson = json;
            _bulkParts = _parts;
        }

        private void DrawBulk(SerializedObject serialized)
        {
            if (Event.current.type == EventType.Layout)
            {
                UpdateBulk();
            }

            if (_bulkOffered)
            {
                EditorGUILayout.Space();
                if (GUILayout.Button(new GUIContent("空欄の候補を確認", "必須の部位と出力先のうち、空の欄に入れる候補を見ます。反映するまで設定は変わりません。")))
                {
                    OpenBulk(settings);
                }
            }

            if (_bulk == null)
            {
                return;
            }

            EditorGUILayout.Space();
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("必須の部位と出力先の候補", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("反映するまで設定は変わりません。モデルの前が +Z でなければ、先に向きの補正を直してください（左右と並び順が変わります）。", EditorStyles.wordWrappedMiniLabel);
                foreach (YakimaTankBulkItem item in _bulk.Items)
                {
                    EditorGUILayout.LabelField($"{Text(item.State)}　{YakimaTankFieldLabels.Label(item.Field)}：{(item.State == YakimaTankBulkState.Choose ? item.Reason : item.Text)}{UnusedText(item)}",
                        EditorStyles.wordWrappedMiniLabel);
                    RecordRow(BulkRow(item.Field), GUILayoutUtility.GetLastRect());
                }

                // 出たり消えたりする知らせは、出力先の欄より下に置く。上で行が増減すると、入力中の欄からフォーカスが外れる。
                DrawBulkOutput();
                foreach (string problem in _bulk.Problems)
                {
                    EditorGUILayout.HelpBox(problem, MessageType.Error);
                }

                YakimaTankBulkItem first = _bulk.Items.FirstOrDefault(item => item.State == YakimaTankBulkState.Choose);
                if (first != null)
                {
                    string where = first.Field == nameof(Settings.outputPrefabPath) ? "上の「出力先（反映前）」で直してください" : "下の部位の欄で選んでください";
                    EditorGUILayout.HelpBox($"次に決める欄：{YakimaTankFieldLabels.Label(first.Field)}（{where}）\n{first.Reason}", MessageType.Info);
                }

                DrawBulkUnused();
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!_bulk.CanApply))
                    {
                        if (GUILayout.Button(BulkButtonText(_bulk)))
                        {
                            ApplyBulk(serialized);
                        }
                    }

                    if (GUILayout.Button("閉じる", GUILayout.Width(60f)))
                    {
                        OpenBulk(null);
                    }
                }
            }
        }

        private void DrawBulkOutput()
        {
            if (_bulk.Output == null)
            {
                return;
            }

            string output = EditorGUILayout.TextField(new GUIContent("出力先（反映前）", "反映すると、手順 8 の出力先に入ります。"), _bulkOutput ?? _bulk.Output);
            if (output != (_bulkOutput ?? _bulk.Output))
            {
                SetBulkOutput(output);
            }

            if (_bulk.FreeOutput != null && GUILayout.Button("空いている出力先を使う：" + _bulk.FreeOutput))
            {
                // 入力中の欄は、離れるまで古い文字を見せ続ける。
                GUIUtility.keyboardControl = 0;
                SetBulkOutput(_bulk.FreeOutput);
            }

            DrawResetOutput(_bulk.Occupancy);
        }

        private void SetBulkOutput(string output)
        {
            _bulkOutput = output;
            _bulkJson = null;
            Repaint();
        }

        /// <summary>一部の輪だけを入れる列で、残した輪があることを、折り畳みを開かなくても分かるようにする。</summary>
        private string UnusedText(YakimaTankBulkItem item)
        {
            YakimaTankPartSide side = item.Field == nameof(Settings.leftWheels) ? YakimaTankPartSide.Left
                : item.Field == nameof(Settings.rightWheels) ? YakimaTankPartSide.Right
                : YakimaTankPartSide.Center;
            int count = side == YakimaTankPartSide.Center ? 0 : _bulk.Unused.Count(unused => unused.Info.Side == side);
            return count == 0 ? string.Empty : $"　※使わない候補 {count} 個";
        }

        private void DrawBulkUnused()
        {
            if (_bulk.Unused.Count == 0)
            {
                return;
            }

            _bulkUnusedOpen = EditorGUILayout.Foldout(_bulkUnusedOpen, $"使わない転輪の候補（{_bulk.Unused.Count}）", true);
            if (_bulkUnusedOpen)
            {
                EditorGUILayout.LabelField(string.Join("\n", _bulk.Unused.Select(unused => $"{unused.Info.DisplayPath}：{unused.Reason}")), EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void ApplyBulk(SerializedObject serialized)
        {
            serialized.ApplyModifiedProperties();
            string error = YakimaTankBulkPlan.Apply(_bulk);
            serialized.Update();
            _bulkJson = null;
            _messages.Clear();
            _messages.Add(error != null
                ? "Error 一括反映：" + error
                : "必須の部位と出力先を設定に反映しました。Undo 1 回で戻せます。設定アセットのファイルにはまだ保存していません（「生成」で保存します）。");
            Repaint();
        }

        /// <summary>押す前に取り違えに気づけるよう、砲塔は実際の名前を出す。</summary>
        private static string BulkButtonText(YakimaTankBulkPlan plan)
        {
            Transform turret = plan.Find(YakimaTankSetupValidator.TurretField)?.Parts.FirstOrDefault();
            return (turret == null ? string.Empty : $"{turret.name} を砲塔に選び、") + "必須部位と出力先を反映";
        }

        private static string Text(YakimaTankBulkState state)
        {
            switch (state)
            {
                case YakimaTankBulkState.Assign: return "［反映予定］";
                case YakimaTankBulkState.Choose: return "［選択が必要］";
                default: return "［保持］";
            }
        }
    }
}
