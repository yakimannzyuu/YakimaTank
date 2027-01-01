using System;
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
        public void 名前から決まらないときは部位ごとに合わない語とシェイプを示し自動では選ばない()
        {
            using (var workspace = new TestWorkspace())
            {
                Mesh left = workspace.CreateShapeMesh("MeshA", "Toward.L");
                Mesh right = workspace.CreateShapeMesh("MeshB", "Toward.R");
                GameObject model = TestWorkspace.EditModel(workspace.CreateModel(withEffectParts: true), root =>
                {
                    Rename(root, "LeftTrack", "BeltA", left);
                    Rename(root, "RightTrack", "BeltB", right);
                });

                foreach (Sides side in new[] { Sides.Left, Sides.Right })
                {
                    var choice = YakimaTankTrackClipSetup.Suggest(YakimaTankTrackClipSetup.Candidates(model), side, null, null);
                    Assert.That(choice.target == null, Is.True);
                    Assert.That(choice.shape, Is.Null.Or.Empty);

                    string reason = Reason(model, side, choice, null, false);

                    Assert.That(reason, Does.Contain("BeltA").And.Contain("BeltB").And.Contain("履帯の語がない").And.Contain("左右の語がない"));
                    Assert.That(reason, Does.Contain("Toward.L").And.Contain("Toward.R"));
                    Assert.That(reason, Does.Contain("Track").And.Contain(side == Sides.Left ? "Left" : "Right"), "合う名前の条件が分からない");
                }
            }
        }

        [Test]
        public void 反対側の語だけの対象と複数の対象は外れた理由を区別する()
        {
            using (var workspace = new TestWorkspace())
            {
                GameObject model = TestWorkspace.EditModel(CreateModel(workspace), root => UnityEngine.Object.DestroyImmediate(root.Find("LeftTrack").gameObject));
                string opposite = Reason(model, Sides.Left, new YakimaTankTrackClipChoice(), null, false);
                Assert.That(opposite, Does.Contain("Tread.R").And.Contain("右の語がある").And.Not.Contain("履帯の語がない"));
            }

            using (var workspace = new TestWorkspace())
            {
                GameObject model = CreateModel(workspace, twoLeftTracks: true);
                string several = Reason(model, Sides.Left, new YakimaTankTrackClipChoice(), null, false);
                Assert.That(several, Does.Contain("2 個").And.Contain("LeftTrack").And.Contain("Track_L").And.Not.Contain("Tread.R"));
            }
        }

        [Test]
        public void 対象があるときはシェイプの名前と数と使わない選択を区別し候補があれば理由を出さない()
        {
            using (var workspace = new TestWorkspace())
            {
                GameObject model = CreateModel(workspace);
                var target = model.transform.Find("LeftTrack").GetComponent<SkinnedMeshRenderer>();
                var none = new YakimaTankTrackClipChoice { target = target };

                Assert.That(Reason(model, Sides.Left, none, null, true), Does.Contain("使わない"));
                Assert.That(Reason(model, Sides.Left, new YakimaTankTrackClipChoice(), null, true), Does.Contain("未選択"));
                Assert.That(Reason(model, Sides.Left,
                    new YakimaTankTrackClipChoice { target = target, shape = "Deformer.toward" }, null, false), Is.Null);

                var stored = new YakimaTankTrackClipSideRecipe { model = YakimaTankAssetIdentity.Of(model), targetPath = "Other" };
                Assert.That(YakimaTankTrackClipSetup.Suggest(YakimaTankTrackClipSetup.Candidates(model), Sides.Left, target, stored).shape, Is.Null, "前提");
                Assert.That(Reason(model, Sides.Left, none, stored, false), Does.Contain("前に"));

                foreach ((string[] shapes, string expected) in new[] { (new[] { "Toward.L" }, "Toward.L"), (new[] { "toward", "forward" }, "2 個") })
                {
                    Mesh mesh = workspace.CreateShapeMesh("Shapes" + shapes.Length, shapes);
                    TestWorkspace.EditModel(model, root => root.Find("LeftTrack").GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh);
                    none.target = model.transform.Find("LeftTrack").GetComponent<SkinnedMeshRenderer>();
                    foreach (bool chosen in new[] { false, true })
                    {
                        Assert.That(Reason(model, Sides.Left, none, null, chosen),
                            Does.Contain(expected).And.Contain("シェイプ").And.Not.Contain("使わない"));
                    }
                }
            }
        }

        [Test]
        public void シェイプのある部位がないモデルと使えない対象は名前の条件と区別する()
        {
            using (var workspace = new TestWorkspace())
            {
                GameObject model = workspace.CreateModel(withEffectParts: true);
                Assert.That(Reason(model, Sides.Left, new YakimaTankTrackClipChoice(), null, false),
                    Does.Contain("シェイプキー").And.Not.Contain("語"));
                var plain = new YakimaTankTrackClipChoice { target = model.transform.Find("LeftTrack").GetComponent<SkinnedMeshRenderer>() };
                Assert.That(Reason(model, Sides.Left, plain, null, false),
                    Does.Contain("LeftTrack").And.Contain("シェイプキー"));

                GameObject other = workspace.CreateModel("OtherTank", withEffectParts: true);
                Assert.That(Reason(other, Sides.Left, plain, null, false), Does.Contain("今のモデル"));

                Mesh mesh = workspace.CreateShapeMesh("Same", "toward");
                TestWorkspace.EditModel(model, root =>
                {
                    Rename(root, "LeftTrack", "Track", mesh);
                    Rename(root, "RightTrack", "Track", mesh);
                });
                Assert.That(Reason(model, Sides.Left, new YakimaTankTrackClipChoice(), null, false),
                    Does.Contain("Track").And.Contain("同じ名前"));
                plain.target = model.transform.Find("Track").GetComponent<SkinnedMeshRenderer>();
                Assert.That(Reason(model, Sides.Left, plain, null, false),
                    Does.StartWith("対象（Model/Track）").And.Contain("1 つに決まりません").And.Contain("同じ名前"), "選んだ対象と同名の部位がある");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void 部位が6個以上なら履帯の語がある部位を先に5個まで並べ残りの数を示す(bool sameNames)
        {
            using (var workspace = new TestWorkspace())
            {
                Mesh mesh = workspace.CreateShapeMesh("Shape", "toward");
                GameObject model = TestWorkspace.EditModel(workspace.CreateModel(), root =>
                {
                    foreach (string name in Enumerable.Range(0, 6).Select(number => sameNames ? "Cloth" : "Cloth" + (char)('A' + number))
                                 .Concat(sameNames ? new[] { "Track", "Track" } : new[] { "Track" }))
                    {
                        var part = new GameObject(name);
                        part.transform.SetParent(root, false);
                        part.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                    }
                });

                string[] lines = Reason(model, Sides.Left, new YakimaTankTrackClipChoice(), null, false)
                    .Split('\n').Where(line => line.StartsWith("・")).ToArray();

                Assert.That(lines, Has.Length.EqualTo(5));
                Assert.That(lines[0], Does.StartWith("・Model/Track："));
                Assert.That(lines[sameNames ? 2 : 1], Does.StartWith("・Model/Cloth"), "ほかの部位は階層の順のまま");
                Assert.That(lines[4], Does.EndWith(sameNames ? "（ほか 3 個）" : "（ほか 2 個）"));
            }
        }

        private static string Reason(GameObject model, Sides side, YakimaTankTrackClipChoice selection, YakimaTankTrackClipSideRecipe stored, bool chosen)
        {
            return YakimaTankTrackClipSetup.NoClipReason(YakimaTankTrackClipGenerator.ListTargets(model), side, selection, stored, chosen);
        }

        private static void Rename(Transform root, string from, string to, Mesh mesh)
        {
            Transform part = root.Find(from);
            part.name = to;
            part.GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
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
        public void 画面経由の明示上書きは前段が割り当てる側の履帯の項目だけを確認後の変更として扱う()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                SetupResult first = YakimaTankTrackClipSetup.GenerateVehicle(settings, null, null, out _, root);
                Assert.That(first.Succeeded, Is.True, first.Error);
                // 対応の記録を外して旧出力にする。
                AssetDatabase.SetLabels(AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath), new string[0]);
                var candidates = YakimaTankTrackClipSetup.Candidates(model);
                var left = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null);
                var right = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Right, null, null);

                // 確認の後に、前段が書く側の項目を手で変えたら、前段の前に止める（前段の意図した変更とは別）。
                YakimaTankOverwriteConfirmation stale = YakimaTankSetupService.CreateOverwriteConfirmation(settings);
                Assert.That(stale, Is.Not.Null);
                float cycle = settings.rightTrackCycleMeters;
                settings.rightTrackCycleMeters = cycle + 0.5f;
                SetupResult stopped = YakimaTankTrackClipSetup.GenerateVehicle(settings, left, right, stale, out var stoppedMessages, root);
                Assert.That(stopped.Succeeded, Is.False);
                Assert.That(stopped.Error, Does.Contain("再確認"));
                Assert.That(stoppedMessages, Is.Empty, "止めた後に前段が走った");
                Assert.That(settings.leftTrackClip, Is.Null);
                Assert.That(AssetDatabase.FindAssets("t:AnimationClip", new[] { workspace.Folder }), Is.Empty, "止めた後に履帯クリップを作った");
                settings.rightTrackCycleMeters = cycle;

                // 確認の後は前段だけが履帯の項目を書き、生成はそれを前段の意図した変更として通す。
                YakimaTankOverwriteConfirmation confirmation = YakimaTankSetupService.CreateOverwriteConfirmation(settings);
                SetupResult result = YakimaTankTrackClipSetup.GenerateVehicle(settings, left, right, confirmation, out var messages, root);

                Assert.That(result.Succeeded, Is.True, result.Error);
                Assert.That(messages.Single(), Does.StartWith("履帯クリップを設定に適用しました。"));
                Assert.That(settings.leftTrackClip, Is.Not.Null);
                Assert.That(settings.rightTrackClip, Is.Not.Null);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath);
                var controller = (AnimatorController)prefab.GetComponent<Animator>().runtimeAnimatorController;
                Assert.That(YakimaTankTrackDisplay.State(controller, YakimaTankTrackDisplay.LeftLayer).motion, Is.SameAs(settings.leftTrackClip));
                Assert.That(YakimaTankTrackDisplay.State(controller, YakimaTankTrackDisplay.RightLayer).motion, Is.SameAs(settings.rightTrackClip));
            }
        }

        [Test]
        public void 画面経由で後段の生成に失敗しても前段の設定保存と履帯クリップ適用は残る()
        {
            using (var workspace = new TestWorkspace())
            {
                string root = workspace.Folder + "/TrackClips";
                GameObject model = CreateModel(workspace);
                var settings = workspace.CreateSettings(model);
                var candidates = YakimaTankTrackClipSetup.Candidates(model);
                var left = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null);
                var right = YakimaTankTrackClipSetup.Suggest(candidates, Sides.Right, null, null);
                string settingsPath = AssetDatabase.GetAssetPath(settings);
                byte[] settingsBefore = File.ReadAllBytes(settingsPath);

                // 前段（設定保存・履帯クリップ適用）の後、後段（Prefab 生成）の保存前に失敗させる。
                YakimaTankSetupService.BeforeSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
                SetupResult result;
                try
                {
                    result = YakimaTankTrackClipSetup.GenerateVehicle(settings, left, right, out var messages, root);
                    Assert.That(messages.Single(), Does.StartWith("履帯クリップを設定に適用しました。"), "前段の適用が済んでいない（判定にならない）");
                }
                finally
                {
                    YakimaTankSetupService.BeforeSaveForTests = null;
                }

                Assert.That(result.Succeeded, Is.False);
                Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath), Is.Null, "後段で失敗した Prefab が残る");

                // 仕様 1.3 節どおり、事前に確定した素材編集や設定保存は巻き戻さない。
                string leftClipPath = YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Left, root);
                string rightClipPath = YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Right, root);
                Assert.That(File.Exists(leftClipPath), Is.True, "左の履帯クリップ素材が消えた");
                Assert.That(File.Exists(rightClipPath), Is.True, "右の履帯クリップ素材が消えた");
                Assert.That(YakimaTankTrackClipRecipe.Find(settings, root), Is.Not.Null, "履帯クリップのレシピが消えた");
                Assert.That(File.ReadAllBytes(settingsPath), Is.Not.EqualTo(settingsBefore), "設定の保存が巻き戻っている");

                YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.Reload(settings);
                Assert.That(AssetDatabase.GetAssetPath(reloaded.leftTrackClip), Is.EqualTo(leftClipPath), "保存された設定が左のクリップを指していない");
                Assert.That(AssetDatabase.GetAssetPath(reloaded.rightTrackClip), Is.EqualTo(rightClipPath), "保存された設定が右のクリップを指していない");
                Assert.That(reloaded.leftTrackTarget, Is.SameAs(left.target), "保存された設定の左の対象が違う");
                Assert.That(reloaded.rightTrackTarget, Is.SameAs(right.target), "保存された設定の右の対象が違う");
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
