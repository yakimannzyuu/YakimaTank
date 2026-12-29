using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Udon;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>「設定に保存」の前に見せる一覧。見せた後に中身が変わったかを、見せた一覧と比べて決める。</summary>
    internal sealed class YakimaTankSavePlan
    {
        internal Settings Settings;
        internal UdonBehaviour Vehicle;
        internal YakimaTankPlayRow[] Rows;

        /// <summary>作業値のほかに、一緒にファイルへ入る未保存の項目。</summary>
        internal string[] Others;

        // 項目の名前だけでは、同じ項目がもう一度変わったことに気づけない。メモリの設定とファイルの中身も比べる。
        internal string SettingsJson;
        internal string FileHash;

        /// <summary>設定が未保存のまま、ファイルも外で変わった。保存すると、ファイルの側の変更が消える。</summary>
        internal bool OverwritesFile;

        internal bool SameAs(YakimaTankSavePlan other)
        {
            return other != null && Settings == other.Settings && Vehicle == other.Vehicle &&
                   Rows.SequenceEqual(other.Rows) && Others.SequenceEqual(other.Others) &&
                   SettingsJson == other.SettingsJson && FileHash == other.FileHash;
        }
    }

    /// <summary>
    /// 「Play で調整」の画面。作業値と設定の比較は YakimaTankWorkingValues、適用と保存は YakimaTankPlayTuning に任せる。
    /// 再適用・出し直し・保存は、押した時点でもう一度比べて検証し、問題があれば車両・設定・作業値のどれも変えない。
    /// </summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private const string PlayTitle = "Play で調整";

        [SerializeField] private bool playPanel = true;

        // この Play で作業値を保存した設定。Play を抜けた後に、生成し直しを案内するために残す。
        [SerializeField] private List<Settings> savedInPlay = new List<Settings>();

        [NonSerialized] private YakimaTankPlayRow[] _playRows = new YakimaTankPlayRow[0];
        [NonSerialized] private IReadOnlyList<YakimaTankDiagnosticEntry> _playDiagnostics = new YakimaTankDiagnosticEntry[0];
        [NonSerialized] private string _playJson;
        [NonSerialized] private bool _hasApplied;
        [NonSerialized] private YakimaTankSavePlan _savePlan;
        [NonSerialized] private bool _savePlanRenewed;

        // 最後に画面へ描いた一覧。押す直前の Layout が一覧を取り直すと、見せていない一覧で保存してしまうので、押したときはこれと比べる。
        [NonSerialized] private YakimaTankSavePlan _drawnPlan;

        // 設定に未保存の変更がなかった最後の時点の、ファイルの中身。一覧に持たせると、一覧を開き直すたびに外での変更を忘れる。
        [NonSerialized] private Settings _cleanSettings;
        [NonSerialized] private string _cleanFileHash;

        /// <summary>右に「Play で調整」を出しているか。false なら手順の中身（Play 中は閲覧だけ）。</summary>
        internal bool ShowsPlay => EditorApplication.isPlaying && playPanel;

        internal IReadOnlyList<YakimaTankPlayRow> PlayRows => _playRows;

        /// <summary>作業値の診断。設定の診断（<see cref="Diagnostics"/>）とは分ける。</summary>
        internal IReadOnlyList<YakimaTankDiagnosticEntry> PlayDiagnostics => _playDiagnostics;

        /// <summary>確かめている保存の一覧。確かめていなければ null。</summary>
        internal YakimaTankSavePlan SavePlan => _savePlan;

        private static bool IsPlayChanging => EditorApplication.isPlaying != EditorApplication.isPlayingOrWillChangePlaymode;

        /// <summary>
        /// 作業値を今の設定に合わせ、比較と検証をやり直す。描画（drawing）では Layout だけで呼ぶ。
        /// 描画では、入力中の欄を合わせない。打つ途中で一瞬だけ元の値と同じになったときに、欄の文字と中身が食い違うため。
        /// </summary>
        internal void UpdatePlay(bool drawing = false)
        {
            Settings working = _working.For(settings);
            _working.Follow(drawing && EditorGUIUtility.editingTextField ? _focusedName : null);
            if (_cleanSettings != settings || !EditorUtility.IsDirty(settings))
            {
                _cleanSettings = settings;
                _cleanFileHash = SettingsFileHash();
            }

            IReadOnlyDictionary<string, object> applied = YakimaTankPlayTuning.AppliedTo(targets.Current?.Vehicle);
            _hasApplied = applied != null;
            _playRows = _working.Rows(applied);
            string json = EditorJsonUtility.ToJson(working);
            if (_playJson != json)
            {
                _playJson = json;
                _playDiagnostics = YakimaTankDiagnosticNavigation.Collect(working).Where(entry => PlayFields.Contains(entry.Diagnostic.Field)).ToArray();
            }

            if (_savePlan == null)
            {
                return;
            }

            YakimaTankSavePlan now = CreateSavePlan();
            if (!now.SameAs(_savePlan))
            {
                _savePlan = now.Rows.Length > 0 && now.Settings == _savePlan.Settings ? now : null;
                _savePlanRenewed = true;
            }
        }

        private string SettingsFileHash()
        {
            return EditorUtility.IsPersistent(settings) ? YakimaTankSetupService.FileHash(AssetDatabase.GetAssetPath(settings)) : null;
        }

        private YakimaTankSavePlan CreateSavePlan()
        {
            string file = SettingsFileHash();
            YakimaTankPlayRow[] rows = _playRows.Where(row => row.Changed).ToArray();
            return new YakimaTankSavePlan
            {
                Settings = settings,
                Vehicle = targets.Current?.Vehicle,
                Rows = rows,
                Others = _unsaved.Except(rows.Select(row => row.Name)).ToArray(),
                SettingsJson = EditorJsonUtility.ToJson(settings),
                FileHash = file,
                OverwritesFile = EditorUtility.IsDirty(settings) && file != _cleanFileHash
            };
        }

        /// <summary>再適用・出し直し・保存を止める、作業値の側の理由。なければ null。</summary>
        internal string PlayProblem()
        {
            string[] conflicts = _playRows.Where(row => row.Conflicts).Select(row => YakimaTankFieldLabels.Label(row.Name)).ToArray();
            return conflicts.Length > 0 ? $"試している間に、設定も別の値に変わりました（{string.Join("、", conflicts)}）。それぞれの行で、残す値を選んでください。"
                : _playDiagnostics.Any(entry => entry.IsError) ? "作業値に Error があります。" + FirstError(_playDiagnostics)
                : null;
        }

        private void SelectPlay()
        {
            SelectStep(step);
            playPanel = true;
        }

        private void DrawPlayPanel()
        {
            EditorGUILayout.LabelField(PlayTitle, EditorStyles.largeLabel);
            EditorGUILayout.LabelField("値を変えただけでは、車両にも設定にも入りません。設定に保存していない値は、Play を抜けると捨てます。", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.HelpBox(_targetText + (_targetMissing ? string.Empty : _hasApplied ? "\nこの車両への適用：記録あり" : "\nこの車両への適用：未確認（この画面から適用した記録がありません）"),
                _targetMissing ? MessageType.Warning : MessageType.None);
            using (new EditorGUI.DisabledScope(IsPlayChanging))
            {
                DrawPlayActions();
                DrawSavePlan();
                var serialized = new SerializedObject(_working.For(settings));
                foreach (var section in YakimaTankFieldLabels.Fields
                    .Where(field => PlayFields.Contains(field.Name))
                    .GroupBy(field => (field.Step, field.Section)))
                {
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField($"{YakimaTankFieldLabels.StepTitle(section.Key.Step.Value)}：{section.Key.Section}", EditorStyles.boldLabel);
                    foreach (YakimaTankFieldInfo field in section)
                    {
                        DrawPlayField(serialized.FindProperty(field.Name));
                    }
                }

                serialized.ApplyModifiedProperties();
            }
        }

        private void DrawPlayActions()
        {
            string problem = PlayProblem();
            int changed = _playRows.Count(row => row.Changed);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(problem != null || _targetMissing))
                {
                    if (GUILayout.Button(new GUIContent("再適用", "作業値を車両に書き、最初の位置に戻します。")))
                    {
                        Reapply();
                    }

                    if (GUILayout.Button(new GUIContent("出し直し", "車両を作り直して、作業値で最初の位置に置きます。")))
                    {
                        Respawn();
                    }
                }

                using (new EditorGUI.DisabledScope(problem != null || changed == 0))
                {
                    if (GUILayout.Button(new GUIContent($"設定に保存（{changed} 項目）", "書く前に、変わる項目の一覧を出します。車両には書きません。")))
                    {
                        AskSave();
                    }
                }
            }

            using (new EditorGUI.DisabledScope(changed == 0))
            {
                if (GUILayout.Button(new GUIContent("作業値を設定の値に戻す", "試した値を捨てます。車両と設定は変えません。")))
                {
                    RevertWorkingValues();
                }
            }

            EditorGUILayout.LabelField("再適用は車両を最初の位置に戻し、出し直しは車両を新しい物に置き換えます。", EditorStyles.wordWrappedMiniLabel);
            if (problem != null)
            {
                EditorGUILayout.HelpBox("再適用・出し直し・保存はできません。" + problem, MessageType.Error);
            }
        }

        /// <summary>保存の前の一覧。設定の値 → 保存する値と、車両に入っている値を並べる。</summary>
        private void DrawSavePlan()
        {
            if (_savePlan == null)
            {
                return;
            }

            if (Event.current.type == EventType.Repaint)
            {
                _drawnPlan = _savePlan;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"設定に保存する {_savePlan.Rows.Length} 項目：{_savePlan.Settings.name}", EditorStyles.boldLabel);
                if (_savePlanRenewed)
                {
                    EditorGUILayout.HelpBox("確かめている間に中身が変わったので、一覧を取り直しました。", MessageType.Warning);
                }

                EditorGUILayout.LabelField(string.Join("\n", _savePlan.Rows.Select(DescribeRow)), EditorStyles.wordWrappedLabel);
                if (_savePlan.Others.Length > 0)
                {
                    EditorGUILayout.HelpBox("設定には、ほかにも未保存の変更があり、一緒にファイルへ保存します：" +
                                            string.Join("、", _savePlan.Others.Select(YakimaTankFieldLabels.Label)), MessageType.Warning);
                }

                if (_savePlan.OverwritesFile)
                {
                    EditorGUILayout.HelpBox("設定のファイルが、Unity の外で変わりました。このまま保存すると、ファイルの側の変更は消えます。残すときは「やめる」を押し、ファイルを確かめてください。", MessageType.Error);
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(PlayProblem() != null))
                    {
                        if (GUILayout.Button("この内容で保存する"))
                        {
                            ConfirmSave(_drawnPlan);
                        }
                    }

                    if (GUILayout.Button("やめる"))
                    {
                        CancelSave();
                    }
                }
            }
        }

        private static string DescribeRow(YakimaTankPlayRow row)
        {
            string applied = row.Applied == null ? "未確認" : YakimaTankSettingsDefaults.Format(row.Applied);
            return $"{YakimaTankFieldLabels.Label(row.Name)}：{YakimaTankSettingsDefaults.Format(row.Setting)} → {YakimaTankSettingsDefaults.Format(row.Working)}（車両：{applied}）";
        }

        /// <summary>作業値の 1 行。設定と違う値には左に青い線を引き、設定の値を添える。</summary>
        private void DrawPlayField(SerializedProperty property)
        {
            YakimaTankPlayRow state = _playRows.FirstOrDefault(row => row.Name == property.propertyPath);
            bool changed = state.Name != null && state.Changed;
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                RecordRow(property.propertyPath, row.rect);
                GUIContent label = YakimaTankFieldLabels.Content(property.propertyPath, property.tooltip);
                Rect rect = EditorGUILayout.GetControlRect(true, EditorGUI.GetPropertyHeight(property.propertyType, label));
                label = EditorGUI.BeginProperty(rect, label, property);
                DrawValue(rect, label, property);
                EditorGUI.EndProperty();
                if (changed)
                {
                    GUILayout.Label("設定 " + YakimaTankSettingsDefaults.Format(state.Setting), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    EditorGUI.DrawRect(new Rect(row.rect.x, row.rect.y, 2f, row.rect.height), ChangedColor);
                }
            }

            string note = state.Name == null ? null : state.Note;
            if (note != null)
            {
                EditorGUILayout.LabelField(note, EditorStyles.wordWrappedMiniLabel);
            }

            foreach (YakimaTankDiagnosticEntry entry in _playDiagnostics.Where(entry => entry.Diagnostic.Field == property.propertyPath))
            {
                EditorGUILayout.HelpBox(entry.Diagnostic.Message, TypeOf(entry));
            }

            if (state.Name != null && state.Conflicts)
            {
                DrawConflict(state);
            }
        }

        private void DrawConflict(YakimaTankPlayRow row)
        {
            EditorGUILayout.HelpBox($"試している間に、設定が {YakimaTankSettingsDefaults.Format(row.Before)} から {YakimaTankSettingsDefaults.Format(row.Setting)} に変わりました。残す値を選んでください。", MessageType.Error);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button($"今の設定の値を使う（{YakimaTankSettingsDefaults.Format(row.Setting)}）"))
                {
                    ResolveConflict(row.Name, false);
                }

                if (GUILayout.Button($"試した値を使う（{YakimaTankSettingsDefaults.Format(row.Working)}）"))
                {
                    ResolveConflict(row.Name, true);
                }
            }
        }

        internal void ResolveConflict(string name, bool keepWorking)
        {
            _working.Resolve(name, keepWorking);
            UpdatePlay();
            LeaveField();
        }

        /// <summary>「作業値を設定の値に戻す」のボタンの処理。</summary>
        internal void RevertWorkingValues()
        {
            _working.Discard();
            _savePlan = null;
            UpdatePlay();
            LeaveField();
        }

        /// <summary>入力中の欄を離れる。離れないと、値を変えた後も入力の途中の文字が見え続ける。</summary>
        private void LeaveField()
        {
            GUIUtility.keyboardControl = 0;
            EditorGUIUtility.editingTextField = false;
            Repaint();
        }

        /// <summary>「再適用」のボタンの処理。</summary>
        internal void Reapply()
        {
            UpdatePlay();
            UdonBehaviour target = targets.Current?.Vehicle;
            string error = PlayProblem() ?? YakimaTankPlayTuning.ReapplyFor(settings, target, _working.For(settings));
            ShowPlayResult(error == null ? "再適用しました: " + target.gameObject.name : "Error 再適用しませんでした: " + error);
        }

        /// <summary>「出し直し」のボタンの処理。成功したら、置き換わった車両を対象にする。</summary>
        internal void Respawn()
        {
            UpdatePlay();
            GameObject respawned = null;
            string error = PlayProblem() ?? YakimaTankPlayTuning.RespawnFor(settings, targets.Current?.Vehicle, _working.For(settings), out respawned);
            if (respawned != null)
            {
                SelectTarget(YakimaTankRuntimeValues.FindVehicle(respawned));
            }

            ShowPlayResult(error == null ? "出し直しました: " + respawned.name
                : respawned != null ? "Error 出し直し: " + error
                : "Error 出し直しませんでした: " + error);
        }

        private void ShowPlayResult(string message)
        {
            _messages.Clear();
            _messages.Add(message);
            Repaint();
        }

        /// <summary>保存の前に、設定のファイルとメモリの差まで調べ直す。</summary>
        private void UpdateSave()
        {
            // 取り込みを待っているファイルの変更に気づかないまま保存すると、その変更を古い設定で消してしまう。
            if (EditorUtility.IsPersistent(settings) && !EditorUtility.IsDirty(settings) && UnsavedFields(settings).Length > 0)
            {
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(settings), ImportAssetOptions.ForceUpdate);
            }

            _unsavedInput = null;
            UpdateUnsaved();
            UpdatePlay();
        }

        /// <summary>「設定に保存」のボタンの処理。書かずに、一覧を出す。</summary>
        internal void AskSave()
        {
            _savePlan = null;
            UpdateSave();
            string problem = PlayProblem();
            if (problem != null)
            {
                ShowPlayResult("Error 作業値を保存しませんでした: " + problem);
                return;
            }

            YakimaTankSavePlan plan = CreateSavePlan();
            _savePlan = plan.Rows.Length > 0 ? plan : null;
            _savePlanRenewed = false;
            _messages.Clear();
            Repaint();
        }

        internal void CancelSave()
        {
            _savePlan = null;
            Repaint();
        }

        /// <summary>「この内容で保存する」のボタンの処理。見せた一覧（shown）と今が違えば、書かずに一覧を取り直す。保存したら true。</summary>
        internal bool ConfirmSave(YakimaTankSavePlan shown)
        {
            if (shown == null)
            {
                return false;
            }

            UpdateSave();
            string problem = PlayProblem();
            if (problem != null || !shown.SameAs(_savePlan))
            {
                ShowPlayResult("Error 作業値を保存しませんでした: " + (problem ?? "確かめている間に中身が変わりました。一覧をもう一度確かめてください。"));
                return false;
            }

            string error = YakimaTankPlayTuning.SaveWorkingValues(_working.For(settings), settings, shown.Rows.Select(row => row.Name).ToArray());
            _savePlan = null;
            UpdatePlay();

            // ファイルに書けなかったときも、設定（メモリ）には値が入る。再生成の案内は要る。
            if (!_playRows.Any(row => row.Changed) && !savedInPlay.Contains(settings))
            {
                savedInPlay.Add(settings);
            }

            if (error != null)
            {
                ShowPlayResult("Error 作業値を保存できませんでした: " + error);
                return false;
            }

            ShowPlayResult($"作業値を設定に保存しました（{shown.Rows.Length} 項目）: {AssetDatabase.GetAssetPath(settings)}\n" +
                           "車両は変えていません。出力 Prefab に入れるには、Play を抜けてから「生成」を押してください。");
            return true;
        }

        /// <summary>設定を替える前に、保存していない作業値をどうするかを聞く。替えてよければ true。</summary>
        private bool ConfirmLeave()
        {
            if (!EditorApplication.isPlaying || settings == null)
            {
                return true;
            }

            UpdatePlay();
            YakimaTankPlayRow[] rows = _playRows.Where(row => row.Changed).ToArray();
            if (rows.Length == 0 || Leave(EditorUtility.DisplayDialogComplex("保存していない作業値",
                $"「{settings.name}」で試した {rows.Length} 項目を、まだ設定に保存していません。\n\n" + string.Join("\n", rows.Select(DescribeRow)),
                "保存して切り替える", "戻る", "破棄して切り替える")))
            {
                return true;
            }

            // Play の画面へ移ったときに、このイベントの残りを描くと、Layout と行の数が合わなくなる。
            GUIUtility.ExitGUI();
            return false;
        }

        /// <summary>確認の答え（DisplayDialogComplex の番号）。保存できなければ、替えずに一覧か理由を見せる。</summary>
        internal bool Leave(int choice)
        {
            if (choice != 0)
            {
                return choice == 2;
            }

            AskSave();

            // ほかの未保存の変更も一緒に保存することになるときは、確認の文に出していないので、一覧で確かめてもらう。
            if (_savePlan != null && _savePlan.Others.Length == 0 && ConfirmSave(_savePlan))
            {
                return true;
            }

            // 手順の中身を見ていると、一覧も、残す値の選択も見えない。
            SelectPlay();
            return false;
        }

        /// <summary>Play の開始と終了で、作業値を捨て、画面と保存の案内を切り替える。</summary>
        private void ChangePlayPanel(PlayModeStateChange change)
        {
            _savePlan = null;
            if (change == PlayModeStateChange.EnteredPlayMode || change == PlayModeStateChange.EnteredEditMode)
            {
                // 描くときに捨てるだけでは、画面が隠れたまま次の Play に入ったときに、前の Play の値が残る。
                _working.Discard();
            }

            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                playPanel = true;
                savedInPlay.Clear();
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                Settings[] waiting = savedInPlay
                    .Where(saved => saved != null && YakimaTankOutputRecord.Evaluate(saved).State != YakimaTankOutputState.Current).ToArray();
                savedInPlay.Clear();
                if (waiting.Length == 0)
                {
                    return;
                }

                if (waiting.Contains(settings))
                {
                    SelectStep(YakimaTankSetupStep.Output);
                }

                _messages.Clear();
                _messages.AddRange(waiting.Select(saved =>
                    $"Play 中に「{saved.name}」へ保存した値は、まだ出力 Prefab に入っていません。{(saved == settings ? string.Empty : "この設定を選んで、")}「生成」を押してください。"));
            }
        }
    }
}
