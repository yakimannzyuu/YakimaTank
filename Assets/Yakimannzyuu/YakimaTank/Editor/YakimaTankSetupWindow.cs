using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// セットアップウィンドウの枠（上の帯・手順・下の帯）。手順の中身は YakimaTankSetupWindow.Steps.cs・Parts.cs（手順 1 の部位）・Rebind.cs（手順 1 の差し替え）・Bulk.cs（手順 1 の一括反映）・TrackClips.cs（手順 6 の履帯）。
    /// 検証・生成・配置は共通の処理（YakimaTankSetupService など）を呼ぶだけで、ここに別の手順を持たない。
    /// </summary>
    public sealed partial class YakimaTankSetupWindow : EditorWindow
    {
        /// <summary>これより狭ければ、左の手順を上のポップアップに畳む（セットアップ画面 SPEC の 6.1）。</summary>
        internal const float NarrowWidth = 480f;

        private const float StepListWidth = 190f;
        private const float MaxMessageHeight = 150f;

        private static readonly YakimaTankSetupStep[] Steps = (YakimaTankSetupStep[])Enum.GetValues(typeof(YakimaTankSetupStep));
        private static readonly string[] LanguageOptions = { "日本語", "ネイティブ" };

        private const string PenginPrefabRoot = "Assets/PENGIN/PENGIN_ParticleFX/Prefabs";
        private static readonly (string Field, string PrefabPath)[] CombatEffectFields =
        {
            (nameof(YakimaTankSetupSettingsV0_8.muzzleFlashPrefab), "OrdnanceVFX/FX_TankGunMuzzle.prefab"),
            (nameof(YakimaTankSetupSettingsV0_8.impactEffectPrefab), "OrdnanceVFX/FX_TankShellImpact.prefab"),
            (nameof(YakimaTankSetupSettingsV0_8.destroyedEffectPrefab), "Fire/FX_SmolderingWreck.prefab"),
            (nameof(YakimaTankSetupSettingsV0_8.destroyedBurstPrefab), "Explosion/FX_GroundMedium.prefab")
        };

        [SerializeField] private YakimaTankSetupSettingsV0_8 settings;
        [SerializeField] private Vector2 scroll;
        [SerializeField] private YakimaTankSetupStep step = YakimaTankSetupStep.Model;
        private readonly YakimaTankWorkingValues _working = new YakimaTankWorkingValues();
        private readonly List<string> _messages = new List<string>();
        private UdonBehaviour _target;
        private Vector2 _stepScroll;
        private Vector2 _messageScroll;
        private bool _narrow;

        [MenuItem("Tools/YakimaTank/Setup")]
        private static void Open()
        {
            GetWindow<YakimaTankSetupWindow>("YakimaTank Setup");
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += Repaint;
            EditorApplication.contextualPropertyMenu += AddCopyIdentifier;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= Repaint;
            EditorApplication.contextualPropertyMenu -= AddCopyIdentifier;
            _working.Discard();
        }

        private void OnGUI()
        {
            if (!EditorApplication.isPlaying)
            {
                // 作業値は Play ごと。抜けたら捨てる（保存していない値を次の Play に持ち越さない）。
                _working.Discard();
            }

            if (Event.current.type == EventType.Layout)
            {
                // 幅の判定を Layout だけで変える。イベントの途中で変わると、Layout と描画で行の数が合わなくなる。
                _narrow = IsNarrow(position.width);
            }

            if (!DrawTop())
            {
                return;
            }

            var serialized = new SerializedObject(settings);
            if (_narrow)
            {
                DrawStepPopup(serialized);
                DrawContent(serialized, position.width);
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawStepList(serialized);
                    DrawContent(serialized, position.width - StepListWidth);
                }
            }

            serialized.ApplyModifiedProperties();
            DrawBottom();
        }

        internal static bool IsNarrow(float width)
        {
            return width < NarrowWidth;
        }

        /// <summary>上の帯。手順を出せる設定が選ばれていれば true。</summary>
        private bool DrawTop()
        {
            if (Selection.activeObject is YakimaTankSetupSettings legacy)
            {
                EditorGUILayout.HelpBox(
                    $"旧設定（設定版 {legacy.schemaVersion}）のため編集・生成はできません。自動変換も行いません。" +
                    "新しい設定（設定版8）を作り、モデル対応と調整値を改めて入力してください。",
                    MessageType.Warning);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUIUtility.labelWidth = 90f;
                var selected = (YakimaTankSetupSettingsV0_8)EditorGUILayout.ObjectField("設定アセット", settings, typeof(YakimaTankSetupSettingsV0_8), false);
                if (selected != settings)
                {
                    settings = selected;
                    _checkField = null;
                }

                if (GUILayout.Button("新しく作る", GUILayout.Width(80f)))
                {
                    CreateSettings();
                }
            }

            if (settings == null)
            {
                return false;
            }

            // 未知の設定版は、編集・保存・生成・配置の入口を出さない（RF-01）。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                EditorGUILayout.HelpBox(unsupported, MessageType.Error);
                return false;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"設定の版 {settings.schemaVersion}", GUILayout.Width(90f));
                GUILayout.FlexibleSpace();
                GUILayout.Label("表示", GUILayout.ExpandWidth(false));
                bool native = YakimaTankFieldLabels.Native;
                bool selected = GUILayout.Toolbar(native ? 1 : 0, LanguageOptions, GUILayout.Width(150f)) == 1;
                if (selected != native)
                {
                    YakimaTankFieldLabels.Native = selected;
                }
            }

            DrawIdentifierSearch();
            DrawLine();
            return true;
        }

        private static void DrawLine()
        {
            EditorGUI.DrawRect(EditorGUILayout.GetControlRect(false, 1f), new Color(0.5f, 0.5f, 0.5f, 0.5f));
        }

        private void DrawStepList(SerializedObject serialized)
        {
            using (var view = new EditorGUILayout.ScrollViewScope(_stepScroll, GUILayout.Width(StepListWidth)))
            {
                _stepScroll = view.scrollPosition;
                string group = null;
                foreach (YakimaTankSetupStep item in Steps)
                {
                    if (StepGroup(item) != group)
                    {
                        group = StepGroup(item);
                        EditorGUILayout.LabelField(group, EditorStyles.miniBoldLabel, GUILayout.Width(StepListWidth - 20f));
                    }

                    if (GUILayout.Toggle(item == step, StepText(serialized, item), StepStyle, GUILayout.Width(StepListWidth - 20f),GUILayout.Height(24f)) && item != step)
                    {
                        SelectStep(item);
                    }
                }
            }
        }

        private void DrawStepPopup(SerializedObject serialized)
        {
            int current = Array.IndexOf(Steps, step);
            int selected = EditorGUILayout.Popup("手順", current, Steps.Select(item => StepText(serialized, item)).ToArray());
            if (selected != current)
            {
                SelectStep(Steps[selected]);
            }
        }

        private static GUIStyle StepStyle => new GUIStyle(EditorStyles.toolbarButton) { alignment = TextAnchor.MiddleLeft, fixedHeight = 0f };

        private static string StepGroup(YakimaTankSetupStep item)
        {
            switch (item)
            {
                case YakimaTankSetupStep.Model: return "必須";
                case YakimaTankSetupStep.Sync: return "詳細";
                case YakimaTankSetupStep.Output: return "仕上げ";
                default: return "調整";
            }
        }

        /// <summary>
        /// 手順の名前と印。必須と仕上げの手順には、まだ印を出さない。✓ は「診断なし」の意味で、
        /// 検証の結果を手順へ結び付けていない間に出すと、確かめたように見えるため（診断の件数は U4）。
        /// </summary>
        private static string StepText(SerializedObject serialized, YakimaTankSetupStep item)
        {
            string text = $"{(int)item} {YakimaTankFieldLabels.StepTitle(item)}";
            if (!YakimaTankSettingsDefaults.IsAdjustable(item))
            {
                return text;
            }

            int changed = YakimaTankSettingsDefaults.ChangedCount(serialized, item);
            return text + (changed == 0 ? "（既定）" : $"（変更 {changed}）");
        }

        private void SelectStep(YakimaTankSetupStep selected)
        {
            step = selected;
            scroll = Vector2.zero;
            _marked = null;
            _revealMarked = false;

            // 入力中の欄を離れないと、次の手順の同じ位置の欄に入力の途中の文字が移って見える。
            GUIUtility.keyboardControl = 0;
            EditorGUIUtility.editingTextField = false;
        }

        private void DrawContent(SerializedObject serialized, float width)
        {
            using (new EditorGUILayout.VerticalScope())
            using (var view = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = view.scrollPosition;
                EditorGUIUtility.labelWidth = Mathf.Clamp(width * 0.45f, 120f, 240f);
                EditorGUIUtility.wideMode = width >= 360f;
                if (EditorApplication.isPlaying)
                {
                    DrawPlayTuning();
                    DrawLine();
                }

                EditorGUILayout.LabelField($"{(int)step} {YakimaTankFieldLabels.StepTitle(step)}", EditorStyles.largeLabel);
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    DrawStep(serialized);
                }
            }
        }

        /// <summary>下の帯。直前の操作の結果と、検証・生成・配置。</summary>
        private void DrawBottom()
        {
            DrawLine();
            DrawMessages();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (_narrow)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        DrawValidateAndGenerate();
                    }

                    DrawPlace();
                }
                else
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        DrawValidateAndGenerate();
                        DrawPlace();
                    }
                }
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.LabelField("Play 中は、設定の編集・生成・配置はできません。", EditorStyles.wordWrappedMiniLabel);
            }
        }

        /// <summary>下の帯に出している、直前の操作の結果。</summary>
        internal IReadOnlyList<string> Messages => _messages;

        private void DrawMessages()
        {
            if (_messages.Count == 0)
            {
                return;
            }

            // 高さを先に決める。手順の中身と自動で分け合うと、結果の欄が潰れるか、長い結果が中身を押し出す。
            float width = Mathf.Max(position.width - 60f, 60f);
            float height = _messages.Sum(message => EditorStyles.helpBox.CalcHeight(new GUIContent(message), width) + 6f) + 6f;
            using (var view = new EditorGUILayout.ScrollViewScope(_messageScroll, GUILayout.Height(Mathf.Clamp(height, 44f, MaxMessageHeight))))
            {
                _messageScroll = view.scrollPosition;
                foreach (string message in _messages)
                {
                    EditorGUILayout.HelpBox(message, message.StartsWith("Error") ? MessageType.Error : MessageType.None);
                }
            }
        }

        private void CreateSettings()
        {
            string path = EditorUtility.SaveFilePanelInProject("設定アセットを作る", "YakimaTankSetupV0_8", "asset", "保存先を選んでください");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            settings = CreateSettingsAsset(path);
            OpenBulk(settings);
            _checkField = null;
            _messages.Clear();
            SelectStep(YakimaTankSetupStep.Model);
        }

        internal static YakimaTankSetupSettingsV0_8 CreateSettingsAsset(string path, string prefabRoot = PenginPrefabRoot)
        {
            var created = CreateInstance<YakimaTankSetupSettingsV0_8>();
            var serialized = new SerializedObject(created);
            FillCombatEffectDefaults(serialized, prefabRoot);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(created, path);

            // SaveAssets は利用者のほかの未保存のアセットまで保存するので、作った設定だけを保存する。
            AssetDatabase.SaveAssetIfDirty(created);
            return created;
        }

        internal static int FillCombatEffectDefaults(SerializedObject serialized, string prefabRoot = PenginPrefabRoot)
        {
            int filled = 0;
            foreach (var field in CombatEffectFields)
            {
                SerializedProperty property = serialized.FindProperty(field.Field);
                if (property.objectReferenceInstanceIDValue != 0)
                {
                    continue;
                }

                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{prefabRoot}/{field.PrefabPath}");
                if (prefab != null)
                {
                    property.objectReferenceValue = prefab;
                    filled++;
                }
            }

            return filled;
        }

        private void DrawValidateAndGenerate()
        {
            if (GUILayout.Button("検証"))
            {
                Validate();
            }

            if (GUILayout.Button("生成"))
            {
                Generate();
            }
        }

        /// <summary>「検証」のボタンの処理。生成前表示は、Editor 連携の事前確認と同じ共通生成計画を見る（何も書かない）。</summary>
        internal void Validate()
        {
            (YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right) = TrackSelections();
            YakimaTankGenerationPlan plan = YakimaTankTrackClipSetup.PlanVehicle(settings, left, right);
            string old = YakimaTankModelRebind.GenerationProblem(settings);
            if (old == null)
            {
                Show(plan.Diagnostics, null, plan);
            }
            else
            {
                // 計画は旧参照を見ないので「書き込めます」と出し得る。止める理由だけを見せる。
                Show(plan.Diagnostics.Append(new SetupDiagnostic { Severity = SetupSeverity.Error, Field = string.Empty, Message = old }), null);
            }
        }

        /// <summary>「生成」のボタンの処理。</summary>
        internal void Generate()
        {
            // 共通の検証は、任意の欄（回すだけの輪・履帯の対象）と装甲の旧参照を Error にしない。設定を保存する前にここで止める。
            string old = YakimaTankModelRebind.GenerationProblem(settings);
            if (old != null)
            {
                _messages.Clear();
                _messages.Add($"Error 生成：{old}\n設定は保存していません。");
                return;
            }

            // 旧出力への上書きは、対象と影響を示した今回限りの明示操作だけを許可する（2C-2）。
            // 取消では前段（設定保存・履帯クリップ適用）も含めて何も書かない。
            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(settings);
            if (confirmation != null &&
                !EditorUtility.DisplayDialog("旧出力の明示上書き", confirmation.Summary,
                    "この対象を上書きする", "取消"))
            {
                _messages.Clear();
                _messages.Add("旧出力の上書きを取り消しました。何も書いていません。");
                return;
            }

            (YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right) = TrackSelections();

            // GenerateVehicle は検証より先に設定を保存する。出力先か Controller の置き場所がふさがっていれば、保存の前に止める。
            YakimaTankGenerationPlan plan = YakimaTankTrackClipSetup.PlanVehicle(settings, left, right);
            if (plan.Conflicts.Count > 0)
            {
                _messages.Clear();
                _messages.Add($"Error 生成：{string.Join(" / ", plan.Conflicts)}\n設定は保存していません。出力先を確かめてください。");
                return;
            }

            SetupResult result = YakimaTankTrackClipSetup.GenerateVehicle(settings, left, right,
                confirmation, out List<string> trackMessages);
            Show(result.Diagnostics, result);
            _messages.AddRange(trackMessages);
        }

        private void DrawPlace()
        {
            if (GUILayout.Button("今のシーンに配置・更新"))
            {
                PlacementResult placement = YakimaTankScenePlacement.Place(settings, EditorSceneManager.GetActiveScene());
                _messages.Clear();
                _messages.Add(placement.Succeeded ? "配置：" + string.Join(" / ", placement.Changes) : "Error 配置：" + placement.Error);
                _messages.AddRange(placement.Conflicts.Select(c => "Error " + c));
            }
        }

        /// <summary>シーンの車両の一覧の状態。手で置いた車両を入れるときと、一覧が古いときに更新する。</summary>
        private void DrawRegistry()
        {
            Scene scene = EditorSceneManager.GetActiveScene();
            List<string> problems = YakimaTankSceneRegistry.Check(scene);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("シーンの車両の一覧", EditorStyles.boldLabel);
            if (problems.Count == 0)
            {
                EditorGUILayout.HelpBox($"一覧は合っています（車両 {YakimaTankSceneRegistry.FindVehicles(scene).Count} 台）。", MessageType.None);
            }
            else
            {
                EditorGUILayout.HelpBox("車両の一覧・開始姿勢か、管理パネル（全車両リセット・Bot の行）に、実際の車両と合わない所があります。このままでは同じ人が持つ車両同士が当たる、復活で開始の位置に戻れない、パネルが使えないなどが起き得て、VRChat SDK のビルドも止まります。\n" + string.Join("\n", problems), MessageType.Warning);
            }

            if (GUILayout.Button("シーンの車両一覧を更新"))
            {
                List<string> changes = YakimaTankSceneRegistry.Update(scene);
                _messages.Clear();
                _messages.Add(changes.Count > 0 ? string.Join(" / ", changes) + "。シーンを保存してください。" : "シーンの車両の一覧は、もう合っています。");
            }
        }

        private void Show(IEnumerable<SetupDiagnostic> diagnostics, SetupResult result,
            YakimaTankGenerationPlan plan = null)
        {
            _messages.Clear();
            _messages.AddRange(diagnostics.Select(d => string.IsNullOrEmpty(d.Field)
                ? $"{d.Severity} {d.Message}"
                : $"{d.Severity} {YakimaTankFieldLabels.Label(d.Field)}: {d.Message}"));
            if (result == null)
            {
                _messages.Add(_messages.Any(m => m.StartsWith("Error")) ? "検証：Error があります。" : "検証：生成できます。");
                if (plan != null)
                {
                    _messages.Add(plan.RequiresExplicitOverwrite
                        ? $"計画：旧出力（対応未記録）のため明示上書きが要ります（出力先 {plan.OutputPath}）。" +
                          $"参照する配置：{string.Join(", ", plan.PlacementReferences)}。" +
                          $"未確認の範囲：{string.Join("。", plan.UnconfirmedScopes)}。"
                        : plan.CanWrite
                        ? $"計画：書き込めます（出力先 {plan.OutputPath}、既存 {(plan.OutputExists ? "あり" : "なし")}）。" +
                          $"前段で書く：{string.Join(", ", plan.FrontStageWrites)}。" +
                          $"作る：{string.Join(", ", plan.Changes.Where(c => c.Kind == YakimaTankGenerationChangeKind.Create).Select(c => c.Path))}。" +
                          $"更新する：{string.Join(", ", plan.Changes.Where(c => c.Kind == YakimaTankGenerationChangeKind.Update).Select(c => c.Path))}。" +
                          $"消す：{string.Join(", ", plan.Changes.Where(c => c.Kind == YakimaTankGenerationChangeKind.Remove).Select(c => c.Path))}。"
                        : $"計画：書き込み不可（競合 {string.Join(", ", plan.Conflicts)}）。");
                }

                return;
            }

            if (!result.Succeeded)
            {
                _messages.Add("Error 生成：" + result.Error + (result.RestoredPrevious ? "（前の成果物に戻しました）" : string.Empty));
                return;
            }

            _messages.Add($"生成：{result.OutputPath}\n作った：{string.Join(", ", result.Created)}\n更新した：{string.Join(", ", result.Updated)}\n消した：{string.Join(", ", result.Removed)}");
        }

        private void DrawPlayTuning()
        {
            EditorGUILayout.LabelField("Play 中の調整（作業値。保存するまで設定には書かない）", EditorStyles.boldLabel);
            YakimaTankSetupSettingsV0_8 working = _working.For(settings);
            UdonBehaviour[] vehicles = FindObjectsOfType<UdonBehaviour>()
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicle))
                .ToArray();
            if (vehicles.Length == 0)
            {
                EditorGUILayout.HelpBox("シーンに車両がありません。", MessageType.Warning);
                return;
            }

            int current = Mathf.Max(0, Array.IndexOf(vehicles, _target));
            current = EditorGUILayout.Popup("対象の車両", current, vehicles.Select(v => v.gameObject.name).ToArray());
            _target = vehicles[current];

            var serialized = new SerializedObject(working);
            DrawPlayFields(serialized);
            serialized.ApplyModifiedProperties();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("再適用"))
            {
                string reapplyError = YakimaTankPlayTuning.ReapplyFor(settings, _target, working);
                _messages.Clear();
                _messages.Add(reapplyError == null ? "再適用しました: " + _target.gameObject.name : "Error 再適用しませんでした: " + reapplyError);
            }

            if (GUILayout.Button("出し直し"))
            {
                string respawnError = YakimaTankPlayTuning.RespawnFor(settings, _target, working, out GameObject respawned);
                _messages.Clear();
                if (respawnError == null)
                {
                    _target = YakimaTankRuntimeValues.FindVehicle(respawned);
                    _messages.Add("出し直しました: " + respawned.name);
                }
                else
                {
                    _messages.Add("Error 出し直しませんでした: " + respawnError);
                }
            }

            if (GUILayout.Button("作業値を設定に保存"))
            {
                string saveError = YakimaTankPlayTuning.SaveWorkingValues(working, settings);
                _messages.Clear();
                _messages.Add(saveError == null
                    ? "作業値を設定に保存しました: " + AssetDatabase.GetAssetPath(settings)
                    : "Error 作業値を保存しませんでした: " + saveError);
            }

            EditorGUILayout.EndHorizontal();
        }
    }
}
