using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Problem = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackClipProblem;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// #17 E2：履帯のクリップのレシピ・候補・再解決と検証。TestWorkspace の戦車の左右の履帯に、4 つのシェイプを持つメッシュを付けた合成のモデルで試す。
    /// どの入力も、正しく解けるか、側と原因の分かる診断 1 つに決まり、誤ったシェイプを選ばないことを確かめる。
    /// </summary>
    public class YakimaTankTrackClipRecipeTests
    {
        // 空白と「.」を含む名前でも、名前のまま扱えるかを見る（E1 と同じ）。
        private const string ShapeA = "Track A";
        private const string ShapeB = "Track.B";
        private const string ShapeC = "C";
        private const string ShapeD = "D";
        private const string LeftBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.LeftTrackPath;
        private const string RightBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.RightTrackPath;
        private static readonly string[] AllShapes = { ShapeA, ShapeB, ShapeC, ShapeD };

        private TestWorkspace _workspace;
        private GameObject _model;
        private YakimaTankSetupSettingsV0_8 _settings;
        private YakimaTankTrackClipRecipe _recipe;

        private string Root => _workspace.Folder + "/TrackClips";

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = CreateTrackedModel("TrackedTank");
            _settings = _workspace.CreateSettings(_model);
            _settings.leftTrackTarget = Renderer(_model, TestWorkspace.LeftTrackPath);
            _settings.rightTrackTarget = Renderer(_model, TestWorkspace.RightTrackPath);
            TestWorkspace.Save(_settings);
            _recipe = YakimaTankTrackClipRecipe.CreateFor(_settings);
        }

        [TearDown]
        public void TearDown()
        {
            if (_recipe != null && !EditorUtility.IsPersistent(_recipe))
            {
                Object.DestroyImmediate(_recipe);
            }

            _workspace.Dispose();
        }

        [Test]
        public void 確かめた左右は採用した順のポーズとそれぞれのRendererのシェイプのバインドに解ける()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            Use(Sides.Right, ShapeD, ShapeA);

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Both);

            AssertSucceeded(resolution);
            YakimaTankTrackClipPlan left = resolution.Plan(Sides.Left);
            Assert.That(left.Target, Is.SameAs(_settings.leftTrackTarget));
            Assert.That(left.BindingPath, Is.EqualTo(LeftBindingPath));
            Assert.That(left.Bindings.Select(Key), Is.EqualTo(new[] { Key(LeftBindingPath, ShapeA), Key(LeftBindingPath, ShapeB), Key(LeftBindingPath, ShapeC) }));
            Assert.That(left.Poses, Is.EqualTo(new[] { new[] { 100f, 0f, 0f }, new[] { 0f, 100f, 0f }, new[] { 0f, 0f, 100f } }));
            Assert.That(left.EndPose, Is.EqualTo(new[] { 100f, 0f, 0f }), "終端は先頭の写し");

            YakimaTankTrackClipPlan right = resolution.Plan(Sides.Right);
            Assert.That(right.Target, Is.SameAs(_settings.rightTrackTarget));
            Assert.That(right.Bindings.Select(Key), Is.EqualTo(new[] { Key(RightBindingPath, ShapeD), Key(RightBindingPath, ShapeA) }));

            // 生成車両と同じ形（ルートの子 Model）に置くと、どのバインドも狙った Renderer に結び付く。
            foreach (YakimaTankTrackClipPlan plan in resolution.Plans)
            {
                foreach (EditorCurveBinding binding in plan.Bindings)
                {
                    Assert.That(AnimatedSource(binding), Is.SameAs(plan.Target), Key(binding));
                }
            }
        }

        [Test]
        public void 候補は元のモデルのSkinnedMeshRendererをモデル自身から階層の順に設定のパスとアニメーションのパスとメッシュの順のシェイプで並べる()
        {
            Mesh rootMesh = CreateMesh("RootMesh", ShapeD, ShapeA);
            _model = EditModel(_model, contents => contents.AddComponent<SkinnedMeshRenderer>().sharedMesh = rootMesh);

            var candidates = YakimaTankTrackClipGenerator.ListTargets(_model);

            Assert.That(candidates.Select(c => c.Renderer), Is.EqualTo(new[] { _model.GetComponent<SkinnedMeshRenderer>(), _settings.leftTrackTarget, _settings.rightTrackTarget }));
            Assert.That(candidates.Select(c => c.ModelPath), Is.EqualTo(new[] { string.Empty, TestWorkspace.LeftTrackPath, TestWorkspace.RightTrackPath }));
            Assert.That(candidates.Select(c => c.BindingPath), Is.EqualTo(new[] { YakimaTankSetupService.ModelName, LeftBindingPath, RightBindingPath }));
            Assert.That(candidates.Select(c => c.Shapes), Is.EqualTo(new[] { new[] { ShapeD, ShapeA }, AllShapes, AllShapes }));
            Assert.That(candidates.Select(c => c.PathProblem), Is.All.Null);
        }

        [Test]
        public void モデル自身のRendererを対象にするとModelのパスに解け生成車両の形でそのRendererに結び付く()
        {
            Mesh rootMesh = CreateMesh("RootMesh", AllShapes);
            _model = EditModel(_model, contents => contents.AddComponent<SkinnedMeshRenderer>().sharedMesh = rootMesh);
            _settings.leftTrackTarget = _model.GetComponent<SkinnedMeshRenderer>();
            Use(Sides.Left, ShapeB, ShapeC);

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);

            AssertSucceeded(resolution);
            YakimaTankTrackClipPlan plan = resolution.Plan(Sides.Left);
            Assert.That(plan.BindingPath, Is.EqualTo(YakimaTankSetupService.ModelName));
            Assert.That(plan.Bindings.Select(Key), Is.EqualTo(new[] { Key(YakimaTankSetupService.ModelName, ShapeB), Key(YakimaTankSetupService.ModelName, ShapeC) }));
            foreach (EditorCurveBinding binding in plan.Bindings)
            {
                Assert.That(AnimatedSource(binding), Is.SameAs(plan.Target), Key(binding));
            }
        }

        [Test]
        public void 保存したレシピはEditorで読み直しても設定のGUIDのフォルダから見つかり同じシェイプとポーズ順とバインドに解ける()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            _recipe.left.MovePose(2, 0);
            _recipe.left.poses.Insert(1, Pose(0f, 0f, 0f));
            YakimaTankTrackClipResolution before = Resolve(Sides.Left);
            AssertSucceeded(before);
            string path = SaveRecipe();
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
            Assert.That(path, Is.EqualTo($"{Root}/{guid}/Editor/TrackRecipe.asset"));

            _settings = TestWorkspace.Reload(_settings);
            Resources.UnloadAsset(_recipe);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            _recipe = YakimaTankTrackClipRecipe.Find(_settings, Root);

            Assert.That(_recipe, Is.Not.Null);
            Assert.That(_recipe.settings, Is.SameAs(_settings));
            YakimaTankTrackClipResolution after = Resolve(Sides.Left);
            AssertSucceeded(after);
            YakimaTankTrackClipPlan expected = before.Plan(Sides.Left);
            YakimaTankTrackClipPlan actual = after.Plan(Sides.Left);
            Assert.That(actual.Target, Is.SameAs(expected.Target));
            Assert.That(actual.Shapes, Is.EqualTo(expected.Shapes));
            Assert.That(actual.Bindings.Select(Key), Is.EqualTo(expected.Bindings.Select(Key)));
            Assert.That(actual.Poses, Is.EqualTo(new[] { new[] { 0f, 0f, 100f }, new[] { 0f, 0f, 0f }, new[] { 100f, 0f, 0f }, new[] { 0f, 100f, 0f } }));
            Assert.That(actual.EndPose, Is.EqualTo(expected.EndPose));
        }

        [Test]
        public void レシピは設定を一方向に指し設定の名前を変えても見つかり複製した設定からは見つからない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            string recipePath = SaveRecipe();
            string settingsPath = AssetDatabase.GetAssetPath(_settings);

            Assert.That(AssetDatabase.GetDependencies(settingsPath, true), Does.Not.Contain(recipePath), "設定がレシピを指している");
            Assert.That(AssetDatabase.GetDependencies(recipePath, false), Does.Contain(settingsPath));

            Assert.That(AssetDatabase.RenameAsset(settingsPath, "Renamed"), Is.Empty);
            Assert.That(YakimaTankTrackClipRecipe.Find(_settings, Root), Is.SameAs(_recipe), "名前を変えたら見つからない");

            string copyPath = _workspace.Folder + "/Copy.asset";
            Assert.That(AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(_settings), copyPath), Is.True);
            var copy = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(copyPath);
            Assert.That(YakimaTankTrackClipRecipe.FolderFor(copy, Root), Is.Not.EqualTo(YakimaTankTrackClipRecipe.FolderFor(_settings, Root)));
            Assert.That(YakimaTankTrackClipRecipe.Find(copy, Root), Is.Null);
        }

        [Test]
        public void 別の設定を指すレシピでは解かない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            YakimaTankSetupSettingsV0_8 other = _workspace.CreateSettings(_model, "OtherSettings");

            AssertOnly(YakimaTankTrackClipGenerator.Resolve(other, _recipe, Sides.Left), Sides.Left, Problem.NotOwner, _settings.name);
        }

        [Test]
        public void メッシュの中のシェイプの並びが変わっても名前で同じシェイプに解き前の番号のシェイプを選ばない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            int oldIndexOfA = _settings.leftTrackTarget.sharedMesh.GetBlendShapeIndex(ShapeA);

            RewriteShapes(_settings.leftTrackTarget.sharedMesh, ShapeD, ShapeC, ShapeB, ShapeA);
            Assert.That(_settings.leftTrackTarget.sharedMesh.GetBlendShapeName(oldIndexOfA), Is.Not.EqualTo(ShapeA), "並びが変わっていない（判定にならない）");

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);

            AssertSucceeded(resolution);
            Assert.That(resolution.Plan(Sides.Left).Shapes, Is.EqualTo(new[] { ShapeA, ShapeB }));
            Assert.That(resolution.Plan(Sides.Left).Bindings.Select(Key), Is.EqualTo(new[] { Key(LeftBindingPath, ShapeA), Key(LeftBindingPath, ShapeB) }));
            Assert.That(YakimaTankTrackClipGenerator.ListShapes(_settings.leftTrackTarget), Is.EqualTo(new[] { ShapeD, ShapeC, ShapeB, ShapeA }));
        }

        [Test]
        public void 採用したシェイプがメッシュから消えると側と名前を示して止まりほかのシェイプで代えない()
        {
            Use(Sides.Left, ShapeA, ShapeB);

            RewriteShapes(_settings.leftTrackTarget.sharedMesh, ShapeA, ShapeC, ShapeD);

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.ShapeMissing, ShapeB);
        }

        // 試験なし：1 つのメッシュに同じ名前のシェイプが 2 つ以上あるときの ShapeAmbiguous。試験のメッシュを作る Mesh.AddBlendShapeFrame は、
        // 既にある名前を「Blend shape name already exists」で断るか、最後のシェイプのフレームに足すので、その形にならない。
        // アセットや SerializedObject の書き換え、FBX の取り込みで作れるかは確かめていない。

        [Test]
        public void モデルを差し替えると古い対象を使わず選び直した後も確かめ直すまで解かない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            GameObject other = CreateTrackedModel("OtherTank");
            _settings.modelPrefab = other;

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.TargetOutsideModel, "OtherTank");

            _settings.leftTrackTarget = Renderer(other, TestWorkspace.LeftTrackPath);
            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.ModelChanged, "TrackedTank", "OtherTank");

            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, Sides.Left);
            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);
            AssertSucceeded(resolution);
            Assert.That(resolution.Plan(Sides.Left).Target, Is.SameAs(_settings.leftTrackTarget));
            Assert.That(AssetDatabase.GetAssetPath(resolution.Plan(Sides.Left).Target), Is.EqualTo(AssetDatabase.GetAssetPath(other)));
        }

        [Test]
        public void 対象のメッシュを差し替えると同じ名前のシェイプがあっても確かめ直すまで解かない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Mesh replacement = CreateMesh("Replacement", AllShapes);
            _model = EditModel(_model, contents => SetMesh(contents, TestWorkspace.LeftTrackPath, replacement));

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.MeshChanged, "Replacement");

            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, Sides.Left);
            AssertSucceeded(Resolve(Sides.Left));
        }

        [Test]
        public void 確かめた後に同じモデルの中で対象だけを変えると前と今の対象を示し確かめ直すまで解かない()
        {
            // 新しい対象に同じメッシュを付け、モデルとメッシュの識別は変わらず、対象だけが変わる形にする。
            Mesh leftMesh = _settings.leftTrackTarget.sharedMesh;
            _model = EditModel(_model, contents => SetMesh(contents, TestWorkspace.RightTrackPath, leftMesh));
            Use(Sides.Left, ShapeA, ShapeB);
            SkinnedMeshRenderer changed = Renderer(_model, TestWorkspace.RightTrackPath);
            _settings.leftTrackTarget = changed;
            Assert.That(changed.sharedMesh, Is.SameAs(leftMesh), "メッシュも変わった（対象だけの変更にならない）");

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.TargetChanged, TestWorkspace.LeftTrackPath + " から " + TestWorkspace.RightTrackPath);

            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, Sides.Left);
            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);
            AssertSucceeded(resolution);
            YakimaTankTrackClipPlan plan = resolution.Plan(Sides.Left);
            Assert.That(plan.Bindings.Select(Key), Is.EqualTo(new[] { Key(RightBindingPath, ShapeA), Key(RightBindingPath, ShapeB) }));
            foreach (EditorCurveBinding binding in plan.Bindings)
            {
                Assert.That(AnimatedSource(binding), Is.SameAs(changed), Key(binding));
            }
        }

        [TestCase("メッシュなし")]
        [TestCase("シェイプキーのないメッシュ")]
        public void シェイプキーのあるメッシュがない対象は側と階層と手順1を示して止まる(string layout)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Mesh mesh = layout == "メッシュなし" ? null : CreateMesh("PlainMesh");
            _model = EditModel(_model, contents => SetMesh(contents, TestWorkspace.LeftTrackPath, mesh));
            Assert.That(YakimaTankTrackClipGenerator.ListShapes(_settings.leftTrackTarget), Is.Empty, "シェイプが残っている（判定にならない）");

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.NoShapes, TestWorkspace.LeftTrackPath, "手順1");
        }

        [TestCase("途中の親が同じ名前", "Tracks")]
        [TestCase("対象が同じ名前", TestWorkspace.LeftTrackPath)]
        [TestCase("名前に区切りの「/」", "Left/Belt")]
        public void アニメーションのパスで1つに決まらない対象は側と階層を示して止まる(string layout, string mentioned)
        {
            Mesh mesh = CreateMesh("BeltMesh", AllShapes);
            _model = EditModel(_model, contents =>
            {
                switch (layout)
                {
                    case "途中の親が同じ名前":
                        AddNode(contents, contents.transform, "Tracks");
                        GameObject second = AddNode(contents, contents.transform, "Tracks");
                        AddNode(contents, second.transform, "Belt").AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                        break;
                    case "対象が同じ名前":
                        AddNode(contents, contents.transform, TestWorkspace.LeftTrackPath);
                        break;
                    default:
                        AddNode(contents, contents.transform, "Left/Belt").AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                        break;
                }
            });
            switch (layout)
            {
                case "途中の親が同じ名前":
                    _settings.leftTrackTarget = _model.transform.Cast<Transform>().Where(child => child.name == "Tracks").ElementAt(1).Find("Belt").GetComponent<SkinnedMeshRenderer>();
                    break;
                case "対象が同じ名前":
                    break;
                default:
                    _settings.leftTrackTarget = _model.transform.Cast<Transform>().Single(child => child.name == "Left/Belt").GetComponent<SkinnedMeshRenderer>();
                    break;
            }

            Use(Sides.Left, ShapeA, ShapeB);

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.AmbiguousPath, mentioned, "手順1");
            YakimaTankTrackTargetCandidate candidate = YakimaTankTrackClipGenerator.ListTargets(_model).Single(c => c.Renderer == _settings.leftTrackTarget);
            Assert.That(candidate.PathProblem, Does.Contain(mentioned), "候補の一覧でも分かる");
        }

        [Test]
        public void 左右が同じRendererでも別のシェイプなら解けそれぞれのバインドが同じRendererに結び付く()
        {
            _settings.rightTrackTarget = _settings.leftTrackTarget;
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Both);

            AssertSucceeded(resolution);
            Assert.That(resolution.Plan(Sides.Left).Bindings.Select(Key), Is.EqualTo(new[] { Key(LeftBindingPath, ShapeA), Key(LeftBindingPath, ShapeB) }));
            Assert.That(resolution.Plan(Sides.Right).Bindings.Select(Key), Is.EqualTo(new[] { Key(LeftBindingPath, ShapeC), Key(LeftBindingPath, ShapeD) }));
            foreach (EditorCurveBinding binding in resolution.Plans.SelectMany(plan => plan.Bindings))
            {
                Assert.That(AnimatedSource(binding), Is.SameAs(_settings.leftTrackTarget), Key(binding));
            }
        }

        [Test]
        public void 左右が同じRendererの同じシェイプを書くと対象とシェイプを示して止まる()
        {
            _settings.rightTrackTarget = _settings.leftTrackTarget;
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeB, ShapeC);

            AssertOnly(Resolve(Sides.Both), Sides.Both, Problem.DuplicateBinding, LeftBindingPath, ShapeB);
        }

        [Test]
        public void 片側だけ作るときは反対側の対象が空でも解け反対側に割り当て済みのクリップと同じ書き込み先だけを止める()
        {
            _settings.rightTrackTarget = null;
            Use(Sides.Left, ShapeA, ShapeB);

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);
            AssertSucceeded(resolution);
            Assert.That(resolution.Plans.Select(plan => plan.Side), Is.EqualTo(new[] { Sides.Left }));

            _settings.rightTrackClip = CreateClip("Hand_R", RightBindingPath, ShapeA);
            AssertSucceeded(Resolve(Sides.Left));

            _settings.rightTrackClip = CreateClip("Hand_R_Shared", LeftBindingPath, ShapeB);
            AssertOnly(Resolve(Sides.Left), Sides.Both, Problem.DuplicateBinding, "Hand_R_Shared", LeftBindingPath, ShapeB);
        }

        [Test]
        public void 対象が空の側は手順1と候補と前に確かめた対象を示して止まる()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            _settings.leftTrackTarget = null;

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.NoTarget, "手順1", "前に確かめた対象は " + TestWorkspace.LeftTrackPath, "候補: " + TestWorkspace.LeftTrackPath, TestWorkspace.RightTrackPath);
        }

        [Test]
        public void 両側とも対象が空なら側ごとに止まる()
        {
            _settings.leftTrackTarget = null;
            _settings.rightTrackTarget = null;

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Both);

            Assert.That(resolution.Plans, Is.Empty);
            Assert.That(resolution.Diagnostics.Select(d => (d.Sides, d.Problem)), Is.EqualTo(new[] { (Sides.Left, Problem.NoTarget), (Sides.Right, Problem.NoTarget) }));
        }

        [Test]
        public void 作る側を選ばないか元のモデルがないと解かない()
        {
            Use(Sides.Left, ShapeA, ShapeB);

            AssertOnly(Resolve(Sides.None), Sides.None, Problem.NoSide);

            _settings.modelPrefab = null;
            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.NoModel, "手順1");
        }

        [Test]
        public void 確かめていない側は解かない()
        {
            _recipe.left.UseShapes(new[] { ShapeA, ShapeB });

            AssertOnly(Resolve(Sides.Left), Sides.Left, Problem.NotConfirmed);
        }

        [Test]
        public void 候補から作るポーズはそのシェイプだけ100の行で並べ替えた順と先頭の写しの終端を保つ()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            Assert.That(_recipe.left.poses.Select(pose => pose.weights), Is.EqualTo(new[] { new[] { 100f, 0f, 0f }, new[] { 0f, 100f, 0f }, new[] { 0f, 0f, 100f } }));

            _recipe.left.MovePose(2, 0);
            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);

            AssertSucceeded(resolution);
            Assert.That(resolution.Plan(Sides.Left).Poses, Is.EqualTo(new[] { new[] { 0f, 0f, 100f }, new[] { 100f, 0f, 0f }, new[] { 0f, 100f, 0f } }));
            Assert.That(resolution.Plan(Sides.Left).EndPose, Is.EqualTo(new[] { 0f, 0f, 100f }));
        }

        [Test]
        public void 先頭と終端の重みが違う1ピッチ型は1つのポーズと終端の重みで解ける()
        {
            Use(Sides.Left, ShapeA);
            _recipe.left.poses[0] = Pose(0f);
            _recipe.left.useEndPose = true;
            _recipe.left.endPose = Pose(100f);

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);

            AssertSucceeded(resolution);
            Assert.That(resolution.Plan(Sides.Left).Poses, Is.EqualTo(new[] { new[] { 0f } }));
            Assert.That(resolution.Plan(Sides.Left).EndPose, Is.EqualTo(new[] { 100f }));
        }

        [Test]
        public void ポーズが2つ以上でも終端を指定すると位相1にその重みを置き先頭の写しにしない()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            _recipe.left.useEndPose = true;
            _recipe.left.endPose = Pose(50f, 0f, 50f);

            YakimaTankTrackClipResolution resolution = Resolve(Sides.Left);

            AssertSucceeded(resolution);
            Assert.That(resolution.Plan(Sides.Left).Poses, Is.EqualTo(new[] { new[] { 100f, 0f, 0f }, new[] { 0f, 100f, 0f }, new[] { 0f, 0f, 100f } }));
            Assert.That(resolution.Plan(Sides.Left).EndPose, Is.EqualTo(new[] { 50f, 0f, 50f }));
        }

        [TestCase("範囲外の重み", Problem.InvalidWeight, "150")]
        [TestCase("有限でない重み", Problem.InvalidWeight, "NaN")]
        [TestCase("0を少し下回る重み", Problem.InvalidWeight, "2 番目のポーズの「" + ShapeA + "」")]
        [TestCase("100を少し超える重み", Problem.InvalidWeight, "2 番目のポーズの「" + ShapeA + "」")]
        [TestCase("正の無限大の重み", Problem.InvalidWeight, "2 番目のポーズの「" + ShapeA + "」")]
        [TestCase("負の無限大の重み", Problem.InvalidWeight, "2 番目のポーズの「" + ShapeA + "」")]
        [TestCase("重みの数が違う", Problem.PoseSize, "2 番目")]
        [TestCase("終端の重みの数が違う", Problem.PoseSize, "終端のポーズの重みが 2 個")]
        [TestCase("同じポーズ", Problem.SamePoses, "1 番目と 3 番目")]
        [TestCase("ポーズなし", Problem.TooFewPoses, "ポーズがありません")]
        [TestCase("ポーズ1つで終端も同じ", Problem.TooFewPoses, "1 つだけ")]
        [TestCase("最後と終端が同じ", Problem.SamePoses, "終端")]
        [TestCase("同じシェイプを2回", Problem.DuplicateShape, ShapeA)]
        [TestCase("シェイプなし", Problem.NoShapesAdopted, ShapeB)]
        public void 誤ったポーズとシェイプの入力は側と原因を示して止まる(string mistake, Problem expected, string mentioned)
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            YakimaTankTrackClipSideRecipe left = _recipe.left;
            switch (mistake)
            {
                case "範囲外の重み":
                    left.poses[1].weights[0] = 150f;
                    break;
                case "有限でない重み":
                    left.poses[1].weights[0] = float.NaN;
                    break;
                case "0を少し下回る重み":
                    left.poses[1].weights[0] = -float.Epsilon;
                    break;
                case "100を少し超える重み":
                    // 100 の次の float。境目に許す幅がないことを見る。
                    left.poses[1].weights[0] = 100.00001f;
                    Assert.That(left.poses[1].weights[0], Is.GreaterThan(100f), "100 に丸められた（判定にならない）");
                    break;
                case "正の無限大の重み":
                    left.poses[1].weights[0] = float.PositiveInfinity;
                    break;
                case "負の無限大の重み":
                    left.poses[1].weights[0] = float.NegativeInfinity;
                    break;
                case "重みの数が違う":
                    left.poses[1].weights.RemoveAt(0);
                    break;
                case "終端の重みの数が違う":
                    left.useEndPose = true;
                    left.endPose = Pose(50f, 50f);
                    break;
                case "同じポーズ":
                    left.poses[2] = Pose(100f, 0f, 0f);
                    break;
                case "ポーズなし":
                    left.poses.Clear();
                    break;
                case "ポーズ1つで終端も同じ":
                    left.poses.RemoveRange(1, 2);
                    break;
                case "最後と終端が同じ":
                    left.useEndPose = true;
                    left.endPose = Pose(0f, 0f, 100f);
                    break;
                case "同じシェイプを2回":
                    left.UseShapes(new[] { ShapeA, ShapeB, ShapeA });
                    break;
                case "シェイプなし":
                    left.UseShapes(new string[0]);
                    break;
                default:
                    Assert.Fail("試験の入力の誤り: " + mistake);
                    break;
            }

            AssertOnly(Resolve(Sides.Left), Sides.Left, expected, mentioned);
        }

        private void Use(Sides side, params string[] shapes)
        {
            _recipe.Side(side).UseShapes(shapes);
            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, side);
        }

        private YakimaTankTrackClipResolution Resolve(Sides sides)
        {
            return YakimaTankTrackClipGenerator.Resolve(_settings, _recipe, sides);
        }

        private static void AssertSucceeded(YakimaTankTrackClipResolution resolution)
        {
            Assert.That(resolution.Diagnostics, Is.Empty, string.Join("\n", resolution.Diagnostics));
            Assert.That(resolution.Plans, Is.Not.Empty);
        }

        /// <summary>解いた側を 1 つも返さず、診断がちょうど 1 つで、側・原因と、側の名前と mentioned を含む文になっている。</summary>
        private static void AssertOnly(YakimaTankTrackClipResolution resolution, Sides sides, Problem problem, params string[] mentioned)
        {
            Assert.That(resolution.Plans, Is.Empty, "診断があるのに解いた側を返した");
            Assert.That(resolution.Diagnostics, Has.Count.EqualTo(1), string.Join("\n", resolution.Diagnostics));
            YakimaTankTrackClipDiagnostic diagnostic = resolution.Diagnostics[0];
            Assert.That(diagnostic.Sides, Is.EqualTo(sides), diagnostic.ToString());
            Assert.That(diagnostic.Problem, Is.EqualTo(problem), diagnostic.ToString());
            if (sides != Sides.None)
            {
                Assert.That(diagnostic.Message, Does.Contain(YakimaTankTrackClipGenerator.Label(sides)));
            }

            foreach (string text in mentioned)
            {
                Assert.That(diagnostic.Message, Does.Contain(text));
            }
        }

        private static YakimaTankTrackClipPose Pose(params float[] weights)
        {
            return new YakimaTankTrackClipPose { weights = weights.ToList() };
        }

        private static string Key(EditorCurveBinding binding)
        {
            return $"{binding.path}|{binding.type?.FullName}|{binding.propertyName}";
        }

        private static string Key(string path, string shape)
        {
            return Key(EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shape));
        }

        /// <summary>
        /// 元のモデルを、生成車両と同じ形（ルートの子 Model）で一時のシーンに置き、バインドが結び付く部品の元（モデルのアセットの中）を返す。
        /// </summary>
        private Object AnimatedSource(EditorCurveBinding binding)
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = ObjectFactory.CreateGameObject(preview, HideFlags.None, "Vehicle");
                var model = (GameObject)PrefabUtility.InstantiatePrefab(_settings.modelPrefab, preview);
                model.name = YakimaTankSetupService.ModelName;
                model.transform.SetParent(root.transform, false);
                Object animated = AnimationUtility.GetAnimatedObject(root, binding);
                return animated == null ? null : PrefabUtility.GetCorrespondingObjectFromSource(animated);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private string SaveRecipe()
        {
            string path = YakimaTankTrackClipRecipe.PathFor(_settings, Root);
            CreateFolders(Path.GetDirectoryName(path).Replace('\\', '/'));
            AssetDatabase.CreateAsset(_recipe, path);
            return path;
        }

        private static void CreateFolders(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            int slash = folder.LastIndexOf('/');
            CreateFolders(folder.Substring(0, slash));
            AssetDatabase.CreateFolder(folder.Substring(0, slash), folder.Substring(slash + 1));
        }

        private AnimationClip CreateClip(string name, string path, string shape)
        {
            var clip = new AnimationClip { name = name };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shape), AnimationCurve.Linear(0f, 0f, 1f, 100f));
            AssetDatabase.CreateAsset(clip, _workspace.Folder + "/" + name + ".anim");
            return clip;
        }

        private static SkinnedMeshRenderer Renderer(GameObject model, string path)
        {
            return model.transform.Find(path).GetComponent<SkinnedMeshRenderer>();
        }

        /// <summary>TestWorkspace の演出の部位のある戦車の、左右の履帯（メッシュなし）に、4 つのシェイプを持つ別々のメッシュを付ける。</summary>
        private GameObject CreateTrackedModel(string name)
        {
            GameObject model = _workspace.CreateModel(name, withEffectParts: true);
            Mesh left = CreateMesh(name + "LeftMesh", AllShapes);
            Mesh right = CreateMesh(name + "RightMesh", AllShapes);
            return EditModel(model, contents =>
            {
                SetMesh(contents, TestWorkspace.LeftTrackPath, left);
                SetMesh(contents, TestWorkspace.RightTrackPath, right);
            });
        }

        private static void SetMesh(GameObject contents, string path, Mesh mesh)
        {
            contents.transform.Find(path).GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
        }

        private static GameObject EditModel(GameObject model, Action<GameObject> edit)
        {
            string path = AssetDatabase.GetAssetPath(model);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                edit(contents);
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        private static GameObject AddNode(GameObject contents, Transform parent, string name)
        {
            GameObject node = ObjectFactory.CreateGameObject(contents.scene, HideFlags.None, name);
            node.transform.SetParent(parent, false);
            return node;
        }

        private Mesh CreateMesh(string name, params string[] shapes)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, new Vector3(0.1f, 0f, 0f), new Vector3(0f, 0.1f, 0f) };
            mesh.triangles = new[] { 0, 1, 2 };
            AddShapes(mesh, shapes);
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, _workspace.Folder + "/" + name + ".asset");
            return mesh;
        }

        private static void AddShapes(Mesh mesh, string[] shapes)
        {
            Vector3[] delta = Enumerable.Repeat(Vector3.forward * 0.01f, mesh.vertexCount).ToArray();
            foreach (string shape in shapes)
            {
                mesh.AddBlendShapeFrame(shape, 100f, delta, null, null);
            }
        }

        /// <summary>同じメッシュのアセット（GUID と local file ID はそのまま）のシェイプを、並びを変えて書き直し、ファイルから読み直す。</summary>
        private static void RewriteShapes(Mesh mesh, params string[] shapes)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            mesh.ClearBlendShapes();
            AddShapes(mesh, shapes);
            EditorUtility.SetDirty(mesh);
            AssetDatabase.SaveAssetIfDirty(mesh);
            Resources.UnloadAsset(mesh);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
    }
}
