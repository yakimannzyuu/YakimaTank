using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>出力 Prefab の状態・配置の保護・操作ごとの結果。照合は YakimaTankOutputRecord、配置は YakimaTankScenePlacement に任せる。</summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private const int MaxShownChanges = 3;

        // 診断と同じ時機に調べ直す（YakimaTankSetupWindow.Diagnostics.cs の UpdateDiagnostics）。
        private YakimaTankOutputStatus _output = new YakimaTankOutputStatus(YakimaTankOutputState.NotGenerated);
        private int _outputVersion;
        private string _generateNote;
        private object _generateNoteInput;
        private string[] _unsaved = new string[0];
        private object _unsavedInput;

        /// <summary>今見せている、出力 Prefab の状態。</summary>
        internal YakimaTankOutputStatus Output => _output;

        /// <summary>「今のシーンに配置・更新」を押せるか。</summary>
        internal bool CanPlace => PlaceProblem(_diagnostics, _output) == null;

        /// <summary>配置を止める理由。なければ null。</summary>
        private static string PlaceProblem(IReadOnlyList<YakimaTankDiagnosticEntry> diagnostics, YakimaTankOutputStatus output)
        {
            if (diagnostics.Any(entry => entry.IsError))
            {
                return "設定に Error があります。直してから「生成」を押してください。";
            }

            switch (output.State)
            {
                case YakimaTankOutputState.Current: return null;
                case YakimaTankOutputState.NotGenerated: return "先に「生成」を押してください。";
                case YakimaTankOutputState.Outdated: return "出力 Prefab が今の設定と合いません。「生成」をやり直してください。";
                default: return "今の設定から生成した Prefab か確かめられません。「生成」をやり直してください。";
            }
        }

        private static string Text(YakimaTankOutputStatus output)
        {
            switch (output.State)
            {
                case YakimaTankOutputState.Current: return "現設定で生成済み";
                case YakimaTankOutputState.NotGenerated: return "未生成";
                case YakimaTankOutputState.Unverified: return "照合未確認";
                default: return $"変更後・再生成が必要（変わったもの：{Names(output.Changes)}）";
            }
        }

        private static string Names(IEnumerable<string> changes)
        {
            // 名前の表の順（モデルが先頭）に並べる。モデルを替えると部位も全部変わるので、元の原因を先に見せる。
            List<string> order = YakimaTankFieldLabels.Fields.Select(field => field.Name).ToList();
            string[] names = changes
                .OrderBy(name => order.Contains(name) ? order.IndexOf(name) : int.MaxValue)
                .Select(YakimaTankFieldLabels.Label).ToArray();
            string rest = names.Length > MaxShownChanges ? $" ほか {names.Length - MaxShownChanges} 件" : string.Empty;
            return string.Join("、", names.Take(MaxShownChanges)) + rest;
        }

        /// <summary>「生成」を押す前に見せる、一緒に保存・作成するもの。Error で生成できないときは null。</summary>
        internal string GenerateNote => _generateNote == null ? null
            : $"生成すると、設定アセットも保存します（未保存の変更：{(_unsaved.Length == 0 ? "なし" : Names(_unsaved))}）。{_generateNote}";

        /// <summary>「生成」が一緒に保存する、まだファイルに入っていない項目を調べる。</summary>
        private void UpdateUnsaved()
        {
            var input = (settings, EditorUtility.IsDirty(settings), EditorUtility.GetDirtyCount(settings));
            if (input.Equals(_unsavedInput))
            {
                return;
            }

            _unsavedInput = input;
            _unsaved = EditorUtility.IsDirty(settings) ? UnsavedFields(settings) : new string[0];
        }

        private static string[] UnsavedFields(YakimaTankSetupSettingsV0_8 settings)
        {
            // AssetDatabase から読むとメモリの設定が返るので、ファイルの中身を別に読む。
            Object[] loaded = InternalEditorUtility.LoadSerializedFileAndForget(AssetDatabase.GetAssetPath(settings));
            try
            {
                YakimaTankSetupSettingsV0_8 stored = loaded.OfType<YakimaTankSetupSettingsV0_8>().FirstOrDefault();
                if (stored == null)
                {
                    return new string[0];
                }

                IReadOnlyDictionary<string, string> before = YakimaTankSetupService.SettingsFingerprint(stored);
                return YakimaTankSetupService.SettingsFingerprint(settings)
                    .Where(pair => before[pair.Key] != pair.Value).Select(pair => pair.Key).ToArray();
            }
            finally
            {
                foreach (Object item in loaded)
                {
                    DestroyImmediate(item);
                }
            }
        }

        /// <summary>計画は検証を何度も流す。数値をドラッグする間に作り直さないよう、履帯に関わる入力が変わったときだけ求める。</summary>
        private void UpdateGenerateNote()
        {
            var input = (settings, settings.modelPrefab, settings.leftTrackClip, settings.rightTrackClip, settings.leftTrackTarget, settings.rightTrackTarget,
                (leftTrackChoice, rightTrackChoice, CanGenerate, _outputVersion));
            if (input.Equals(_generateNoteInput))
            {
                return;
            }

            _generateNoteInput = input;
            _generateNote = null;
            if (!CanGenerate)
            {
                return;
            }

            (YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right) = TrackSelections();
            _generateNote = TrackClipNote(settings, left, right);
        }

        /// <summary>「生成」が作る履帯のクリップと、作らない側の理由。root は、テストが開発用の素材に触れないための出力先。</summary>
        internal static string TrackClipNote(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right,
            string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            YakimaTankGenerationPlan plan = YakimaTankTrackClipSetup.PlanVehicle(settings, left, right, root);
            string[] created = plan.FrontStageWrites
                .Where(change => change.Target == YakimaTankGenerationTargetKind.TrackClip).Select(change => change.Path).ToArray();

            // 候補があっても、正規のクリップがもうあるなどの理由で作らない側は、計画の診断に理由がある。
            string skipped = string.Concat(plan.Diagnostics.Where(item =>
                (item.Field == nameof(settings.leftTrackClip) && settings.leftTrackClip == null) ||
                (item.Field == nameof(settings.rightTrackClip) && settings.rightTrackClip == null)).Select(item => item.Message));
            string[] undecided = new[] { (Clip: settings.leftTrackClip, Choice: left, Name: "左"), (Clip: settings.rightTrackClip, Choice: right, Name: "右") }
                .Where(side => side.Clip == null && string.IsNullOrEmpty(side.Choice.shape)).Select(side => side.Name).ToArray();
            return "履帯のクリップ：" +
                   (created.Length == 0 ? "新しく作りません。" : $"作って割り当てます（{string.Join("、", created.Select(System.IO.Path.GetFileName))}）。") +
                   skipped + (undecided.Length == 0 ? string.Empty : $"{string.Join("・", undecided)}の履帯は作りません（理由は手順 6 の「履帯」）。");
        }

        /// <summary>下の帯の、出力・配置・生成の行。設定の診断とは別に出す。</summary>
        private void DrawOutputSummary()
        {
            EditorGUILayout.LabelField("出力：" + Text(_output), EditorStyles.wordWrappedLabel);
            string problem = PlaceProblem(_diagnostics, _output);
            EditorGUILayout.LabelField("配置：" + PlacementText(EditorSceneManager.GetActiveScene()) +
                                       (problem == null ? string.Empty : "。配置・更新できません。" + problem), EditorStyles.wordWrappedLabel);
            if (_generateNote != null)
            {
                EditorGUILayout.LabelField(GenerateNote, EditorStyles.wordWrappedMiniLabel);
            }
        }

        internal string PlacementText(Scene scene)
        {
            string place = $"シーン「{SceneName(scene)}」に";
            return FindContainer(scene) == null ? place + "未配置"
                : !HasPlacedOutput(scene) ? place + "配置の入れ物はあるが、今の出力 Prefab の車両はない"
                : _output.State == YakimaTankOutputState.Current ? place + "配置済み"
                : place + "配置済み（今の設定の結果とは限りません）";
        }

        /// <summary>入れ物の中の車両が、今の出力 Prefab から置いたものか。出力先を変えた後は、前の Prefab の車両が残る。</summary>
        private bool HasPlacedOutput(Scene scene)
        {
            Transform container = FindContainer(scene);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath);
            return container != null && prefab != null && YakimaTankScenePlacement.FindVehicleInstance(container, prefab) != null;
        }

        private static string SceneName(Scene scene)
        {
            return string.IsNullOrEmpty(scene.name) ? "無題" : scene.name;
        }

        /// <summary>この設定の車両の入れ物。なければ null。</summary>
        private Transform FindContainer(Scene scene)
        {
            if (string.IsNullOrEmpty(settings.placementId) || !scene.IsValid() || !scene.isLoaded)
            {
                return null;
            }

            string container = YakimaTankScenePlacement.ContainerName(settings.placementId);
            return scene.GetRootGameObjects()
                .Where(root => root.name == YakimaTankScenePlacement.RootName)
                .Select(root => root.transform.Find(container))
                .FirstOrDefault(found => found != null);
        }

        /// <summary>手順 8 の、出力 Prefab の状態。</summary>
        private void DrawOutputState()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("出力 Prefab の状態", EditorStyles.boldLabel);
            string note = _output.State == YakimaTankOutputState.Unverified
                ? "\nこの設定から生成した記録がありません（前の版か別の PC で生成した、ほかの設定が同じ出力先へ生成したなど）。一度「生成」すると確かめられます。"
                : string.Empty;
            bool stale = _output.State == YakimaTankOutputState.Outdated || _output.State == YakimaTankOutputState.Unverified;
            EditorGUILayout.HelpBox(Text(_output) + note, stale ? MessageType.Warning : MessageType.None);
        }

        /// <summary>手順 8 の、今のシーンの配置。競合を直す入れ物へ移れる。</summary>
        private void DrawPlacementState()
        {
            Scene scene = EditorSceneManager.GetActiveScene();
            Transform container = FindContainer(scene);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("今のシーンの配置", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(PlacementText(scene), EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(container == null))
            {
                if (GUILayout.Button(new GUIContent("配置の入れ物を選ぶ", "Hierarchy で、この設定の車両の入れ物を選びます。配置の競合は、この中を直します。")))
                {
                    Selection.activeTransform = container;
                    EditorGUIUtility.PingObject(container);
                }
            }

            DrawMovedContainer();
        }

        private void DrawPlace()
        {
            using (new EditorGUI.DisabledScope(!CanPlace))
            {
                if (GUILayout.Button("今のシーンに配置・更新"))
                {
                    Place();
                }
            }
        }

        /// <summary>「今のシーンに配置・更新」のボタンの処理。</summary>
        internal void Place()
        {
            _messages.Clear();
            _diagnosticsJson = null;
            Repaint();

            // 描いた後に外から変わった設定・素材・出力でも、古い出力を置かない。
            string problem = PlaceProblem(YakimaTankDiagnosticNavigation.Collect(settings), YakimaTankOutputRecord.Evaluate(settings, true));
            if (problem != null)
            {
                _messages.Add($"Error 配置：{problem}\nシーンと設定は変えていません。");
                return;
            }

            Scene scene = EditorSceneManager.GetActiveScene();
            PlacementResult placement = YakimaTankScenePlacement.Place(settings, scene);
            if (placement.Succeeded)
            {
                // 選んでいる車両は変えない。未選択のときだけ、今置いた車両を選ぶ。
                if (targets.Current == null)
                {
                    targets.Forget();
                }

                targets.MarkStale();
                _messages.Add($"配置：シーン「{SceneName(scene)}」：{string.Join(" / ", placement.Changes)}");
                return;
            }

            _messages.Add($"Error 配置：シーン「{SceneName(scene)}」：{placement.Error}");
            Transform container = FindContainer(scene);
            string where = container == null ? string.Empty : $"{YakimaTankScenePlacement.RootName}/{container.name}：";
            _messages.AddRange(placement.Conflicts.Select(conflict => $"Error 競合：{where}{conflict}"));
            if (placement.Changes.Count > 0)
            {
                // 初回の位置と配置 ID は、置く前に設定へ保存している。
                _messages.Add("失敗の前に済んだこと（戻していません）：" + string.Join(" / ", placement.Changes));
            }
        }

        /// <summary>生成の結果を、素材・車両・配置に分けて出す。before は生成の前の出力の中身。</summary>
        private void ShowGenerated(SetupResult result, IEnumerable<string> trackMessages, bool wroteFirst, IReadOnlyDictionary<string, string> before)
        {
            _messages.Clear();
            AddDiagnosticMessages(result.Diagnostics);
            string[] tracks = trackMessages.ToArray();
            _messages.AddRange(tracks.Select(message => message.StartsWith("Error") ? message : "素材：" + message));
            if (result.Succeeded)
            {
                _messages.Add($"車両：生成しました（{result.OutputPath}）\n作った：{string.Join(", ", result.Created)}\n更新した：{string.Join(", ", result.Updated)}\n消した：{string.Join(", ", result.Removed)}");
                _messages.Add("配置：この操作では置いていません。" +
                              (HasPlacedOutput(EditorSceneManager.GetActiveScene()) ? "今のシーンに置いてある車両には、Prefab の変更が自動で入ります。" : string.Empty));
                return;
            }

            _messages.Add("Error 生成：" + result.Error);

            // 生成の申告ではなく、ファイルの中身を前と比べて示す。
            string[] different = before.Where(pair => YakimaTankSetupService.FileHash(pair.Key) != pair.Value).Select(pair => pair.Key).ToArray();
            string[] kept = before.Where(pair => pair.Value != YakimaTankSetupService.MissingFile).Select(pair => pair.Key).Except(different).ToArray();
            _messages.Add(kept.Length > 0 ? "前のまま残っている出力：" + string.Join(", ", kept) : "前のまま残っている出力はありません。");
            if (different.Length > 0)
            {
                _messages.Add("Error 前の状態に戻っていない出力：" + string.Join(", ", different));
            }

            if (wroteFirst)
            {
                _messages.Add("設定の保存と履帯のクリップの結果は、車両の生成に失敗しても戻しません。");
            }
        }
    }
}
