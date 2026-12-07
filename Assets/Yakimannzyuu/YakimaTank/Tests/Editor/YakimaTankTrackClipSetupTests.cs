using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public sealed class YakimaTankTrackClipSetupTests
    {
        [Test]
        public void 履帯名と左右表記から前進シェイプを選ぶ()
        {
            using (var workspace = new TestWorkspace())
            {
                GameObject model = CreateModel(workspace);
                var candidates = YakimaTankTrackClipSetup.Candidates(model);
                var left = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null);
                var right = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Right, null, null);

                Assert.That(left.target.name, Is.EqualTo("LeftTrack"));
                Assert.That(left.shape, Is.EqualTo("Deformer.toward"));
                Assert.That(right.target.name, Is.EqualTo("Tread.R"));
                Assert.That(right.shape, Is.EqualTo("Deformer.toward"));
            }
        }

        [Test]
        public void 左候補が複数なら空欄になり手動で選んだ対象を優先する()
        {
            using (var workspace = new TestWorkspace())
            {
                GameObject model = CreateModel(workspace, twoLeftTracks: true);
                var candidates = YakimaTankTrackClipSetup.Candidates(model);
                var manual = model.transform.Find("Track_L").GetComponent<SkinnedMeshRenderer>();

                Assert.That(YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null).target, Is.Null);
                Assert.That(YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, manual, null).target, Is.SameAs(manual));
                Assert.That(YakimaTankTrackClipSetup.SuggestShape(new[] { "forward", "toward" }), Is.Null);
                Assert.That(YakimaTankTrackClipSetup.SuggestShape(new[] { "backward" }), Is.Null);
            }
        }

        [Test]
        public void 未設定側だけを生成し手製素材と二回目の生成で既存出力を保持する()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                var candidates = YakimaTankTrackClipSetup.Candidates(model);
                var left = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null);
                var right = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Right, null, null);
                string rightPath = workspace.Folder + "/ManualRight.anim";
                var handMade = new AnimationClip();
                AnimationUtility.SetEditorCurve(handMade, TestWorkspace.TrackShape("Model/Tread.R", "Deformer.toward"),
                    AnimationCurve.Linear(0, 0, 1, 100));
                AssetDatabase.CreateAsset(handMade, rightPath);
                settings.rightTrackClip = handMade;
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssetIfDirty(settings);

                var first = YakimaTankTrackClipSetup.Apply(settings, left, right, root: root);

                Assert.That(first.Single(), Does.StartWith("履帯クリップを設定に適用しました。"));
                Assert.That(settings.leftTrackTarget, Is.SameAs(left.target));
                Assert.That(settings.rightTrackTarget, Is.Null);
                Assert.That(settings.rightTrackClip, Is.SameAs(handMade));
                Assert.That(YakimaTankTrackClipRecipe.Find(settings, root).left.shapes, Is.EqualTo(new[] { left.shape }));
                var clip = settings.leftTrackClip;
                var binding = AnimationUtility.GetCurveBindings(clip).Single();
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                Assert.That(binding.path, Is.EqualTo("Model/LeftTrack"));
                Assert.That(binding.propertyName, Is.EqualTo("blendShape.Deformer.toward"));
                Assert.That(curve.keys.Select(key => key.time), Is.EqualTo(new[] { 0f, 1f }));
                Assert.That(curve.keys.Select(key => key.value), Is.EqualTo(new[] { 0f, 100f }));
                Assert.That(curve.Evaluate(0.5f), Is.EqualTo(50f).Within(0.01f));
                Assert.That(AnimationUtility.GetAnimationClipSettings(clip).loopTime, Is.True);
                Assert.That(AnimationUtility.GetAnimationEvents(clip), Is.Empty);

                string path = AssetDatabase.GetAssetPath(clip);
                byte[] before = File.ReadAllBytes(path);
                Assert.That(YakimaTankTrackClipSetup.Apply(settings, left, right, root: root), Is.Empty);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(settings.leftTrackClip, Is.SameAs(clip));
                Assert.That(settings.rightTrackClip, Is.SameAs(handMade));
            }
        }

        [Test]
        public void 適用に失敗すると仮の履帯対象と保存した素材を残さない()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                string settingsPath = AssetDatabase.GetAssetPath(settings);
                byte[] before = File.ReadAllBytes(settingsPath);
                var left = YakimaTankTrackClipSetup.Suggest(YakimaTankTrackClipSetup.Candidates(model), Sides.Left, null, null);
                YakimaTankTrackClipAssets.BeforeSettingsWriteForTests = request => request.Values.Add("invalid", 1);
                try
                {
                    var result = YakimaTankTrackClipSetup.Apply(settings, left, null, root: root);
                    Assert.That(result.Single(), Does.StartWith("Error 履帯クリップ"));
                    Assert.That(settings.leftTrackTarget, Is.Null);
                    Assert.That(settings.leftTrackClip, Is.Null);
                    Assert.That(YakimaTankTrackClipRecipe.Find(settings, root), Is.Null);
                    Assert.That(File.Exists(YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Left, root)), Is.False);
                    Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
                }
                finally
                {
                    YakimaTankTrackClipAssets.BeforeSettingsWriteForTests = null;
                }
            }
        }

        [Test]
        public void 再生成の確認を取り消すと割当済みのクリップと設定を保持する()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                var left = YakimaTankTrackClipSetup.Suggest(YakimaTankTrackClipSetup.Candidates(model), Sides.Left, null, null);
                YakimaTankTrackClipSetup.Apply(settings, left, null, root: root);
                AnimationClip clip = settings.leftTrackClip;
                Assert.That(clip, Is.Not.Null);
                string clipPath = AssetDatabase.GetAssetPath(clip);
                byte[] before = File.ReadAllBytes(clipPath);

                left.shape = "backward";
                string shown = null;
                var result = YakimaTankTrackClipSetup.Apply(settings, left, null, description =>
                {
                    shown = description;
                    return false;
                }, root: root);

                Assert.That(result, Is.Empty);
                Assert.That(shown, Does.Contain("上書き").And.Contain("backward").And.Contain(clipPath));
                Assert.That(File.ReadAllBytes(clipPath), Is.EqualTo(before));
                Assert.That(settings.leftTrackClip, Is.SameAs(clip));
                Assert.That(YakimaTankTrackClipRecipe.Find(settings, root).left.shapes, Is.EqualTo(new[] { "Deformer.toward" }));
            }
        }

        [Test]
        public void セットアップ生成で新規クリップを左右のAnimatorへ結線する()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                var candidates = YakimaTankTrackClipSetup.Candidates(model);
                var left = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null);
                var right = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Right, null, null);

                var result = YakimaTankTrackClipSetup.GenerateVehicle(settings, left, right, out var messages, root);

                Assert.That(result.Succeeded, Is.True, result.Error);
                Assert.That(messages.Single(), Does.StartWith("履帯クリップを設定に適用しました。"));
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath);
                var controller = (AnimatorController)prefab.GetComponent<Animator>().runtimeAnimatorController;
                var leftLayer = controller.layers.Single(layer => layer.name == YakimaTankTrackDisplay.LeftLayerName);
                var rightLayer = controller.layers.Single(layer => layer.name == YakimaTankTrackDisplay.RightLayerName);
                Assert.That(leftLayer.stateMachine.states.Single().state.motion, Is.SameAs(settings.leftTrackClip));
                Assert.That(rightLayer.stateMachine.states.Single().state.motion, Is.SameAs(settings.rightTrackClip));
            }
        }

        [Test]
        public void 確認中にシェイプを持つメッシュが差し替わると作成を中止する()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                var left = YakimaTankTrackClipSetup.Suggest(YakimaTankTrackClipSetup.Candidates(model), Sides.Left, null, null);
                Mesh original = left.target.sharedMesh;
                Mesh replacement = workspace.CreateShapeMesh("Replacement", left.shape);
                try
                {
                    var messages = YakimaTankTrackClipSetup.Apply(settings, left, null, _ =>
                    {
                        left.target.sharedMesh = replacement;
                        return true;
                    }, root: root);

                    Assert.That(messages.Single(), Does.StartWith("確認後に"));
                    Assert.That(settings.leftTrackClip, Is.Null);
                    Assert.That(settings.leftTrackTarget, Is.Null);
                    Assert.That(File.Exists(YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Left, root)), Is.False);
                }
                finally
                {
                    left.target.sharedMesh = original;
                }
            }
        }

        private static GameObject CreateModel(TestWorkspace workspace, bool twoLeftTracks = false)
        {
            var mesh = workspace.CreateShapeMesh("TrackMesh", "Deformer.toward", "backward");
            return TestWorkspace.EditModel(workspace.CreateModel(withEffectParts: true), root =>
            {
                root.Find("LeftTrack").GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                Transform right = root.Find("RightTrack");
                right.name = "Tread.R";
                right.GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                if (twoLeftTracks)
                {
                    var other = new GameObject("Track_L");
                    other.transform.SetParent(root, false);
                    other.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                }
            });
        }
    }
}
