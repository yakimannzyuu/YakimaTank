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
        [SerializeField] private YakimaTankSetupSettingsV0_8 trackChoiceSettings;
        [SerializeField] private GameObject trackChoiceModel;
        [SerializeReference] private YakimaTankTrackClipChoice leftTrackChoice;
        [SerializeReference] private YakimaTankTrackClipChoice rightTrackChoice;

        private YakimaTankTrackClipChoice _leftTrackSelection;
        private YakimaTankTrackClipChoice _rightTrackSelection;

        private void DrawTrackClips()
        {
            if (trackChoiceSettings != settings || trackChoiceModel != settings.modelPrefab)
            {
                leftTrackChoice = null;
                rightTrackChoice = null;
                trackChoiceSettings = settings;
                trackChoiceModel = settings.modelPrefab;
            }

            var candidates = YakimaTankTrackClipSetup.Candidates(settings.modelPrefab);
            var recipe = YakimaTankTrackClipRecipe.Find(settings);
            var serialized = new SerializedObject(settings);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("履帯クリップ", EditorStyles.boldLabel);
            _leftTrackSelection = DrawTrackSide(serialized, candidates, recipe?.left, Sides.Left, ref leftTrackChoice);
            _rightTrackSelection = DrawTrackSide(serialized, candidates, recipe?.right, Sides.Right, ref rightTrackChoice);
            serialized.ApplyModifiedProperties();

            using (new EditorGUI.DisabledScope(
                string.IsNullOrEmpty(_leftTrackSelection.shape) && string.IsNullOrEmpty(_rightTrackSelection.shape)))
            {
                if (GUILayout.Button("選択した履帯クリップを作成・再生成"))
                {
                    _messages.Clear();
                    _messages.AddRange(YakimaTankTrackClipSetup.Apply(settings, _leftTrackSelection, _rightTrackSelection,
                        description => EditorUtility.DisplayDialog("履帯クリップの作成・再生成", description, "実行", "キャンセル")));
                }
            }
        }

        private YakimaTankTrackClipChoice DrawTrackSide(SerializedObject serialized,
            IReadOnlyList<YakimaTankTrackTargetCandidate> candidates, YakimaTankTrackClipSideRecipe stored,
            Sides side, ref YakimaTankTrackClipChoice edit)
        {
            bool left = side == Sides.Left;
            EditorGUILayout.LabelField(left ? "左の履帯" : "右の履帯");
            using (new EditorGUI.IndentLevelScope())
            {
                var assigned = serialized.FindProperty(left ?
                    nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) : nameof(YakimaTankSetupSettingsV0_8.rightTrackClip));
                EditorGUILayout.PropertyField(assigned, new GUIContent("割当済みクリップ"));
                if (assigned.objectReferenceValue != null)
                {
                    var playbackTarget = serialized.FindProperty(left ?
                        nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget) : nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget));
                    string[] playbackOptions = new[] { "クリップから解決" }
                        .Concat(candidates.Select(candidate => candidate.BindingPath)).ToArray();
                    int playback = candidates.ToList().FindIndex(candidate => candidate.Renderer == playbackTarget.objectReferenceValue) + 1;
                    if (playback == 0 && playbackTarget.objectReferenceValue != null)
                    {
                        playback = playbackOptions.Length;
                        playbackOptions = playbackOptions.Concat(new[] { "現在の対象を解決できません" }).ToArray();
                    }

                    int chosen = EditorGUILayout.Popup("割当済みクリップの再生対象", playback, playbackOptions);
                    if (chosen != playback)
                    {
                        playbackTarget.objectReferenceValue = chosen == 0 ? null : candidates[chosen - 1].Renderer;
                    }
                }
                EditorGUILayout.PropertyField(serialized.FindProperty(left ?
                    nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters) : nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters)),
                    new GUIContent("周期距離 (m)"));

                if (stored?.model == null || !stored.model.SameAs(YakimaTankAssetIdentity.Of(settings.modelPrefab)))
                {
                    stored = null;
                }

                var suggestion = YakimaTankTrackClipSetup.Suggest(candidates, side,
                    YakimaTankTrackClipGenerator.Target(settings, side), stored);
                var selection = edit ?? suggestion;
                var choices = candidates.ToArray();
                string[] options = new[] { "未選択" }.Concat(choices.Select(item => item.BindingPath)).ToArray();
                int index = Array.FindIndex(choices, item => item.Renderer == selection.target);
                int rendererIndex = EditorGUILayout.Popup("生成用 Renderer", index + 1, options) - 1;
                if (rendererIndex != index)
                {
                    var target = rendererIndex < 0 ? null : choices[rendererIndex];
                    edit = selection = new YakimaTankTrackClipChoice
                    {
                        target = target?.Renderer,
                        shape = target == null ? null : YakimaTankTrackClipSetup.SuggestShape(target.Shapes)
                    };
                }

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
                    selection = suggestion;
                }

                if (YakimaTankTrackClipGenerator.Clip(settings, side) == null && string.IsNullOrEmpty(selection.shape))
                {
                    EditorGUILayout.HelpBox("履帯を使う場合は、対象と前進シェイプを選んでください。", MessageType.None);
                }

                return selection;
            }
        }
    }
}
