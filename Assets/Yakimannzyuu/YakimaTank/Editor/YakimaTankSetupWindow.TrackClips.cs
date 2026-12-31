using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed partial class YakimaTankSetupWindow
    {
        private const string TrackTargetNone = "クリップから解決";

        [SerializeField] private YakimaTankSetupSettingsV0_8 trackChoiceSettings;
        [SerializeField] private GameObject trackChoiceModel;
        [SerializeReference] private YakimaTankTrackClipChoice leftTrackChoice;
        [SerializeReference] private YakimaTankTrackClipChoice rightTrackChoice;
        [SerializeField] private bool showTrackCreation;

        private IReadOnlyList<YakimaTankTrackTargetCandidate> _trackTargets;
        private GameObject _trackTargetsModel;
        private Hash128 _trackTargetsHash;
        private bool _trackTargetsStale;

        /// <summary>
        /// 生成とその予定に渡す左右の選択。手順 6 を描いたときの値を使い回さず、そのつど求める。
        /// 使い回すと、手順 6 を開かずに生成したときに、未割当の側の初回作成が抜ける。
        /// </summary>
        internal (YakimaTankTrackClipChoice Left, YakimaTankTrackClipChoice Right) TrackSelections()
        {
            ForgetOldTrackChoices();
            var candidates = YakimaTankTrackClipSetup.Candidates(settings.modelPrefab);
            var recipe = YakimaTankTrackClipRecipe.Find(settings);
            return (TrackSelection(settings, candidates, recipe?.left, Sides.Left, leftTrackChoice),
                TrackSelection(settings, candidates, recipe?.right, Sides.Right, rightTrackChoice));
        }

        /// <summary>片側の選択。利用者が選んでいればそれ、なければ対象・レシピ・名前からの候補。</summary>
        internal static YakimaTankTrackClipChoice TrackSelection(YakimaTankSetupSettingsV0_8 settings,
            IReadOnlyList<YakimaTankTrackTargetCandidate> candidates, YakimaTankTrackClipSideRecipe stored,
            Sides side, YakimaTankTrackClipChoice edit)
        {
            if (edit != null)
            {
                return edit;
            }

            return YakimaTankTrackClipSetup.Suggest(candidates, side, YakimaTankTrackClipGenerator.Target(settings, side), StoredForModel(settings, stored));
        }

        /// <summary>レシピの片側。別のモデルで確かめた物なら null。</summary>
        private static YakimaTankTrackClipSideRecipe StoredForModel(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipSideRecipe stored)
        {
            return stored?.model != null && stored.model.SameAs(YakimaTankAssetIdentity.Of(settings.modelPrefab)) ? stored : null;
        }

        /// <summary>
        /// 画面に出す、今のモデルの対象の全部。描くたびに全階層を調べないよう、モデルかアセットの中身が変わったときだけ調べ直す。
        /// 調べ直しは Layout だけで行う。途中で行が増減すると、Layout と描画の数が合わなくなる。
        /// 生成と作成に渡す選択（<see cref="TrackSelections"/>）には使わず、そのつど調べる。
        /// </summary>
        private IReadOnlyList<YakimaTankTrackTargetCandidate> TrackTargets(GameObject model)
        {
            bool changed = _trackTargets == null || _trackTargetsModel != model;
            if (!changed && Event.current.type != EventType.Layout)
            {
                return _trackTargets;
            }

            Hash128 hash = AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(model));
            if (changed || _trackTargetsStale || hash != _trackTargetsHash)
            {
                _trackTargets = YakimaTankTrackClipGenerator.ListTargets(model);
                _trackTargetsModel = model;
                _trackTargetsHash = hash;
                _trackTargetsStale = false;
                TrackTargetScans++;
            }

            return _trackTargets;
        }

        /// <summary>履帯の対象を調べた回数（描き直しだけでは調べ直さないことを、テストで確かめる）。</summary>
        internal int TrackTargetScans { get; private set; }

        /// <summary>クリップが空の側に出す文。自動で作る候補か、作らない理由。targets は今のモデルの対象の全部。</summary>
        internal static string TrackClipText(YakimaTankSetupSettingsV0_8 settings,
            IReadOnlyList<YakimaTankTrackTargetCandidate> targets, YakimaTankTrackClipSideRecipe stored,
            Sides side, YakimaTankTrackClipChoice edit)
        {
            YakimaTankTrackTargetCandidate[] candidates = YakimaTankTrackClipSetup.Candidates(targets);
            YakimaTankTrackClipChoice selection = TrackSelection(settings, candidates, stored, side, edit);
            string reason = YakimaTankTrackClipSetup.NoClipReason(targets, side, selection, StoredForModel(settings, stored), edit != null);
            if (reason != null)
            {
                return $"クリップなし。この側の履帯は動きません。\n自動で作らない理由：{reason}\n" + (candidates.Length == 0 && targets.Any(item => item.Shapes.Length > 0)
                    ? "動かすには、元のモデルで部位の名前を直し、同じ階層に同じ名前が並ばないようにしてください（名前に「/」も使えません）。"
                    : candidates.Length == 0
                    ? "動かすには、シェイプキーのある履帯を持つモデルにするか、手で作ったクリップを割り当ててください。"
                    : "作るときは「クリップ作成」で対象と前進シェイプを選んでください。");
            }

            YakimaTankTrackTargetCandidate target = candidates.FirstOrDefault(candidate => candidate.Renderer == selection.target);
            return target == null
                ? "クリップなし。この側の履帯は動きません。「クリップ作成」で対象と前進シェイプを選び直してください。"
                : $"クリップなし。作成の候補は {target.BindingPath} / {selection.shape}。作成済みのクリップがなければ、次の「生成」で作って割り当てます。作らないときは「クリップ作成」で「使わない」を選んでください。";
        }

        /// <summary>設定かモデルが替わったら、前のモデルの部位を指す選択を捨てる。</summary>
        private void ForgetOldTrackChoices()
        {
            if (trackChoiceSettings == settings && trackChoiceModel == settings.modelPrefab)
            {
                return;
            }

            leftTrackChoice = null;
            rightTrackChoice = null;
            trackChoiceSettings = settings;
            trackChoiceModel = settings.modelPrefab;
        }

        /// <summary>手順 6 の「履帯」。再生する対象の編集欄は手順 1 だけに置き、ここでは見せるだけにする。</summary>
        private void DrawTrackClips(SerializedObject serialized)
        {
            ForgetOldTrackChoices();
            IReadOnlyList<YakimaTankTrackTargetCandidate> targets = TrackTargets(settings.modelPrefab);
            var candidates = YakimaTankTrackClipSetup.Candidates(targets);
            var recipe = YakimaTankTrackClipRecipe.Find(settings);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(YakimaTankFieldLabels.TrackSection, EditorStyles.boldLabel);
            DrawTrackAssignment(serialized, targets, recipe?.left, Sides.Left, leftTrackChoice);
            DrawTrackAssignment(serialized, targets, recipe?.right, Sides.Right, rightTrackChoice);
            showTrackCreation = EditorGUILayout.Foldout(showTrackCreation, "クリップ作成", true);
            if (!showTrackCreation)
            {
                return;
            }

            using (new EditorGUI.IndentLevelScope())
            {
                var left = DrawTrackCreation(candidates, recipe?.left, Sides.Left, ref leftTrackChoice);
                var right = DrawTrackCreation(candidates, recipe?.right, Sides.Right, ref rightTrackChoice);
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(left.shape) && string.IsNullOrEmpty(right.shape)))
                {
                    if (GUILayout.Button("選択した履帯クリップを作成・再生成"))
                    {
                        serialized.ApplyModifiedProperties();
                        _messages.Clear();
                        _messages.AddRange(YakimaTankTrackClipSetup.Apply(settings, left, right,
                            description => EditorUtility.DisplayDialog("履帯クリップの作成・再生成", description, "実行", "キャンセル")));
                        serialized.Update();
                    }
                }
            }
        }

        private void DrawTrackAssignment(SerializedObject serialized, IReadOnlyList<YakimaTankTrackTargetCandidate> targets,
            YakimaTankTrackClipSideRecipe stored, Sides side, YakimaTankTrackClipChoice edit)
        {
            YakimaTankTrackTargetCandidate[] candidates = YakimaTankTrackClipSetup.Candidates(targets);
            bool left = side == Sides.Left;
            DrawField(serialized.FindProperty(left
                ? nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) : nameof(YakimaTankSetupSettingsV0_8.rightTrackClip)));
            DrawField(serialized.FindProperty(left
                ? nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters) : nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters)));

            string targetName = left
                ? nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget) : nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget);
            var target = new YakimaTankReferenceChoices(serialized.FindProperty(targetName),
                candidates.Select(candidate => candidate.Renderer).ToArray(),
                candidates.Select(candidate => candidate.BindingPath).ToArray(), TrackTargetNone);
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                RecordRow(targetName, row.rect);
                EditorGUILayout.LabelField(YakimaTankFieldLabels.Content(targetName), new GUIContent(target.Options[target.Index]));
                RecordLabeledField(targetName);
                if (GUILayout.Button(new GUIContent("手順 1 で選ぶ", targetName), GUILayout.Width(100f)))
                {
                    GoTo(targetName);
                }
            }

            DrawFullPath(targetName, target.Options[target.Index], EditorStyles.label, 100f);

            if (YakimaTankTrackClipGenerator.Clip(settings, side) != null)
            {
                return;
            }

            EditorGUILayout.HelpBox(TrackClipText(settings, targets, stored, side, edit), MessageType.None);
        }

        /// <summary>次に作るクリップの作業選択。設定には保存しない。</summary>
        private YakimaTankTrackClipChoice DrawTrackCreation(IReadOnlyList<YakimaTankTrackTargetCandidate> candidates,
            YakimaTankTrackClipSideRecipe stored, Sides side, ref YakimaTankTrackClipChoice edit)
        {
            EditorGUILayout.LabelField(side == Sides.Left ? "左の履帯" : "右の履帯");
            using (new EditorGUI.IndentLevelScope())
            {
                var selection = TrackSelection(settings, candidates, stored, side, edit);
                var choices = candidates.ToArray();
                string[] options = new[] { "未選択" }.Concat(choices.Select(item => item.BindingPath)).ToArray();
                int index = Array.FindIndex(choices, item => item.Renderer == selection.target);
                int rendererIndex = EditorGUILayout.Popup("生成用 Renderer", index + 1, options) - 1;
                string pathRow = "create:" + (side == Sides.Left ? nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget) : nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget));
                RecordLabeledField(pathRow);
                if (rendererIndex != index)
                {
                    var target = rendererIndex < 0 ? null : choices[rendererIndex];
                    edit = selection = new YakimaTankTrackClipChoice
                    {
                        target = target?.Renderer,
                        shape = target == null ? null : YakimaTankTrackClipSetup.SuggestShape(target.Shapes)
                    };
                }

                DrawFullPath(pathRow, options[rendererIndex + 1], EditorStyles.popup, 0f);

                var activeTarget = rendererIndex < 0 ? null : choices[rendererIndex];
                if (activeTarget != null)
                {
                    string[] shapes = activeTarget.Shapes.GroupBy(shape => shape).Where(group => group.Count() == 1)
                        .Select(group => group.Key).ToArray();
                    string[] shapeOptions = new[] { "使わない" }.Concat(shapes).ToArray();
                    int previous = Array.IndexOf(shapes, selection.shape) + 1;
                    int selected = EditorGUILayout.Popup("前進 1 ピッチのシェイプ（0→100）", previous, shapeOptions);
                    if (selected != previous)
                    {
                        edit = selection = new YakimaTankTrackClipChoice
                        {
                            target = activeTarget.Renderer,
                            shape = selected == 0 ? null : shapes[selected - 1]
                        };
                    }
                }

                if (edit != null && GUILayout.Button("候補を選び直す"))
                {
                    edit = null;
                    selection = TrackSelection(settings, candidates, stored, side, null);
                }

                return selection;
            }
        }
    }
}
