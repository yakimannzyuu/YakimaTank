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
        [SerializeField] private YakimaTankSetupSettings trackChoiceSettings;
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
                    AssetDatabase.SaveAssetIfDirty(settings);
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
                EditorGUILayout.PropertyField(serialized.FindProperty(left ?
                    nameof(YakimaTankSetupSettings.leftTrackClip) : nameof(YakimaTankSetupSettings.rightTrackClip)),
                    new GUIContent("割当済みクリップ"));
                EditorGUILayout.PropertyField(serialized.FindProperty(left ?
                    nameof(YakimaTankSetupSettings.leftTrackCycleMeters) : nameof(YakimaTankSetupSettings.rightTrackCycleMeters)),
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
                int rendererIndex = EditorGUILayout.Popup("対象 Renderer", index + 1, options) - 1;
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
