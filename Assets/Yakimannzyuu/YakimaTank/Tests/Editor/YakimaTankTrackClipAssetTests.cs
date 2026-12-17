using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Problem = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackClipProblem;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// #17 E4：組み立てたクリップの、正規の出力（設定の GUID のフォルダの Track_L.anim・Track_R.anim とレシピ）への保存と再生成、所有の確認、失敗したときの戻し。
    /// モデルは E2・E3 と同じ合成のもの（TestWorkspace の戦車の左右の履帯に、4 つのシェイプを持つ別々のメッシュ）。出力の置き場所は試験の一時のフォルダの下。
    /// 「差分 0 件」は、一時のフォルダの下のすべてのファイル（.meta を含む）のバイトとフォルダの一覧で比べる。
    /// </summary>
    public class YakimaTankTrackClipAssetTests
    {
        private const string ShapeA = "Track A";
        private const string ShapeB = "Track.B";
        private const string ShapeC = "C";
        private const string ShapeD = "D";
        private const string LeftBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.LeftTrackPath;
        private const string RightBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.RightTrackPath;
        private static readonly string[] AllShapes = { ShapeA, ShapeB, ShapeC, ShapeD };

        private readonly List<YakimaTankTrackClipBuild> _builds = new List<YakimaTankTrackClipBuild>();
        private readonly List<TestWorkspace> _others = new List<TestWorkspace>();
        private TestWorkspace _workspace;
        private YakimaTankSetupSettingsV0_8 _settings;
        private YakimaTankTrackClipRecipe _recipe;

        private string Root => _workspace.Folder + "/TrackClips";

        private string LeftPath => YakimaTankTrackClipAssets.ClipPathFor(_settings, Sides.Left, Root);

        private string RightPath => YakimaTankTrackClipAssets.ClipPathFor(_settings, Sides.Right, Root);

        private string RecipePath => YakimaTankTrackClipRecipe.PathFor(_settings, Root);

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _settings = CreateTrackedSettings(_workspace);
            _recipe = YakimaTankTrackClipRecipe.CreateFor(_settings);
        }

        [TearDown]
        public void TearDown()
        {
            YakimaTankTrackClipAssets.BeforeWriteForTests = null;
            YakimaTankTrackClipAssets.AfterWriteForTests = null;
            foreach (YakimaTankTrackClipBuild build in _builds)
            {
                build.Dispose();
            }

            _builds.Clear();
            if (_recipe != null && !EditorUtility.IsPersistent(_recipe))
            {
                Object.DestroyImmediate(_recipe);
            }

            foreach (TestWorkspace other in _others)
            {
                other.Dispose();
            }

            _others.Clear();
            _workspace.Dispose();
        }

        [Test]
        public void 書く前の確認は側ごとの正規の出力先と新しく作るか上書きするかを返し何も書かない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            string[] before = Snapshot();

            YakimaTankTrackClipOutputPlan first = YakimaTankTrackClipAssets.Plan(_settings, _recipe, Sides.Both, Root);

            Assert.That(first.Diagnostics, Is.Empty, string.Join("\n", first.Diagnostics));
            string folder = $"{Root}/{AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings))}";
            Assert.That(first.RecipePath, Is.EqualTo(folder + "/Editor/TrackRecipe.asset"));
            Assert.That(first.Outputs.Select(output => (output.Side, output.Path, output.Write, output.Clip)), Is.EqualTo(new[]
            {
                (Sides.Left, folder + "/Track_L.anim", YakimaTankTrackClipWrite.Create, (AnimationClip)null),
                (Sides.Right, folder + "/Track_R.anim", YakimaTankTrackClipWrite.Create, (AnimationClip)null)
            }));
            Assert.That(Snapshot(), Is.EqualTo(before), "確かめるだけで書いた");

            SaveSucceeded(Sides.Both);
            before = Snapshot();
            YakimaTankTrackClipOutputPlan second = YakimaTankTrackClipAssets.Plan(_settings, _recipe, Sides.Left, Root);

            Assert.That(second.Diagnostics, Is.Empty, string.Join("\n", second.Diagnostics));
            Assert.That(second.Outputs, Has.Count.EqualTo(1));
            Assert.That(second.Output(Sides.Left).Write, Is.EqualTo(YakimaTankTrackClipWrite.Overwrite));
            Assert.That(second.Output(Sides.Left).Clip, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)));
            Assert.That(Snapshot(), Is.EqualTo(before), "確かめるだけで書いた");
        }

        [Test]
        public void 初回は設定のGUIDのフォルダに左右のクリップとレシピを作り読み直した中身が組み立てたものと同じで出力を記録する()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);
            Use(Sides.Right, ShapeD, ShapeC);
            string recipeBefore = EditorJsonUtility.ToJson(_recipe);
            YakimaTankTrackClipBuild build = Build(Sides.Both);
            string left = DescribeClip(build.Clip(Sides.Left));
            string right = DescribeClip(build.Clip(Sides.Right));
            YakimaTankTrackClipRecipe given = _recipe;

            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

            AssertSucceeded(result);
            Assert.That(result.Outputs.Select(output => (output.Side, output.Path, output.Write)), Is.EqualTo(new[]
            {
                (Sides.Left, LeftPath, YakimaTankTrackClipWrite.Create),
                (Sides.Right, RightPath, YakimaTankTrackClipWrite.Create)
            }));
            Assert.That(DescribeClip(Reload(LeftPath)), Is.EqualTo(left));
            Assert.That(DescribeClip(Reload(RightPath)), Is.EqualTo(right));
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(LeftPath), Has.Length.EqualTo(1));

            YakimaTankTrackClipRecipe stored = result.Recipe;
            Assert.That(AssetDatabase.GetAssetPath(stored), Is.EqualTo(RecipePath));
            Assert.That(YakimaTankTrackClipRecipe.Find(_settings, Root), Is.SameAs(stored));
            Assert.That(stored.settings, Is.SameAs(_settings));
            Assert.That(stored.left.output.SameAs(YakimaTankAssetIdentity.Of(Reload(LeftPath))), Is.True, "左の出力を記録していない");
            Assert.That(stored.right.output.SameAs(YakimaTankAssetIdentity.Of(Reload(RightPath))), Is.True, "右の出力を記録していない");
            Assert.That(stored.left.shapes, Is.EqualTo(AllShapes), "レシピの入力を保存していない");
            Assert.That(stored.right.shapes, Is.EqualTo(new[] { ShapeD, ShapeC }), "レシピの入力を保存していない");
            Assert.That(EditorUtility.IsPersistent(given), Is.False, "渡した新しいレシピそのものを保存した");
            Assert.That(EditorJsonUtility.ToJson(given), Is.EqualTo(recipeBefore), "渡した新しいレシピを書き換えた");

            build.Dispose();
            Assert.That(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath), Is.Not.Null, "組み立ての結果を捨てると保存したクリップも消えた");
            Assert.That(_settings.leftTrackClip, Is.Null, "設定に書き込んだ");
            Assert.That(_settings.rightTrackClip, Is.Null, "設定に書き込んだ");
        }

        [Test]
        public void 二回再生成してもGUIDとlocal_file_IDと設定からの参照を保ちキーを減らすと前のカーブと手で足したカーブとイベントが残らない()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);
            Use(Sides.Right, ShapeA, ShapeB, ShapeC, ShapeD);
            SaveSucceeded(Sides.Both);
            (string guid, long localId) leftIds = Ids(Reload(LeftPath));
            (string guid, long localId) rightIds = Ids(Reload(RightPath));
            (string guid, long localId) recipeIds = Ids(_recipe);
            _settings.leftTrackClip = Reload(LeftPath);
            _settings.rightTrackClip = Reload(RightPath);
            TestWorkspace.Save(_settings);
            Assert.That(Written(Reload(LeftPath)), Has.Length.EqualTo(4), "初回のカーブが 4 本でない（判定にならない）");

            // 1 回目：シェイプとポーズを減らす（左 4 本 × 5 キー → 2 本 × 3 キー）。
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeD, ShapeC, ShapeB);
            RegenerateAndCheck(new[] { (LeftBindingPath, ShapeA), (LeftBindingPath, ShapeB) }, new[] { (RightBindingPath, ShapeD), (RightBindingPath, ShapeC), (RightBindingPath, ShapeB) });
            Assert.That(AnimationUtility.GetEditorCurve(Reload(LeftPath), Binding(LeftBindingPath, ShapeA)).keys.Select(key => key.time), Is.EqualTo(new[] { 0f, 0.5f, 1f }));

            // 2 回目の前に、Animation ウィンドウで手で足したように、正規の左に Transform のカーブとイベントを足して保存する。
            AnimationClip edited = Reload(LeftPath);
            AnimationUtility.SetEditorCurve(edited, EditorCurveBinding.FloatCurve(YakimaTankSetupService.ModelName, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0f, 0f, 1f, 1f));
            AnimationUtility.SetAnimationEvents(edited, new[] { new AnimationEvent { time = 0.5f, functionName = "Hand" } });
            EditorUtility.SetDirty(edited);
            AssetDatabase.SaveAssetIfDirty(edited);
            Assert.That(AnimationUtility.GetAnimationEvents(Reload(LeftPath)), Has.Length.EqualTo(1), "手の編集が保存されていない（判定にならない）");

            // 2 回目：左は 1 つのシェイプの 0→100（2 キー）に減らす。
            _recipe.left.UseShapes(new[] { ShapeA });
            _recipe.left.poses[0] = Pose(0f);
            _recipe.left.useEndPose = true;
            _recipe.left.endPose = Pose(100f);
            Use(Sides.Right, ShapeC, ShapeD);
            RegenerateAndCheck(new[] { (LeftBindingPath, ShapeA) }, new[] { (RightBindingPath, ShapeC), (RightBindingPath, ShapeD) });
            AnimationClip leftClip = Reload(LeftPath);
            Assert.That(AnimationUtility.GetEditorCurve(leftClip, Binding(LeftBindingPath, ShapeA)).keys.Select(key => (key.time, key.value)), Is.EqualTo(new[] { (0f, 0f), (1f, 100f) }));
            Assert.That(AnimationUtility.GetAnimationEvents(leftClip), Is.Empty, "手で足したイベントが残った");
            Assert.That(AnimationUtility.GetCurveBindings(leftClip).Select(binding => binding.type), Is.All.EqualTo(typeof(SkinnedMeshRenderer)), "手で足した Transform のカーブが残った");

            void RegenerateAndCheck((string path, string shape)[] leftCurves, (string path, string shape)[] rightCurves)
            {
                YakimaTankTrackClipBuild build = Build(Sides.Both);
                string left = DescribeClip(build.Clip(Sides.Left));
                string right = DescribeClip(build.Clip(Sides.Right));

                YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

                AssertSucceeded(result);
                Assert.That(result.Outputs.Select(output => output.Write), Is.All.EqualTo(YakimaTankTrackClipWrite.Overwrite));
                Assert.That(result.Recipe, Is.SameAs(_recipe));
                AnimationClip savedLeft = Reload(LeftPath);
                AnimationClip savedRight = Reload(RightPath);
                Assert.That(Ids(savedLeft), Is.EqualTo(leftIds), "左の GUID か local file ID が変わった");
                Assert.That(Ids(savedRight), Is.EqualTo(rightIds), "右の GUID か local file ID が変わった");
                Assert.That(Ids(_recipe), Is.EqualTo(recipeIds), "レシピの GUID か local file ID が変わった");
                Assert.That(DescribeClip(savedLeft), Is.EqualTo(left));
                Assert.That(DescribeClip(savedRight), Is.EqualTo(right));
                Assert.That(Written(savedLeft), Is.EquivalentTo(leftCurves.Select(curve => Key(curve.path, curve.shape))), "左に前のカーブが残った");
                Assert.That(Written(savedRight), Is.EquivalentTo(rightCurves.Select(curve => Key(curve.path, curve.shape))), "右に前のカーブが残った");
                Assert.That(AssetDatabase.LoadAllAssetsAtPath(LeftPath), Has.Length.EqualTo(1));
                Assert.That(AssetDatabase.LoadAllAssetsAtPath(RightPath), Has.Length.EqualTo(1));
                Assert.That(_recipe.left.output.SameAs(YakimaTankAssetIdentity.Of(savedLeft)), Is.True);
                Assert.That(_recipe.right.output.SameAs(YakimaTankAssetIdentity.Of(savedRight)), Is.True);

                YakimaTankSetupSettingsV0_8 settings = TestWorkspace.Reload(_settings);
                Assert.That(settings.leftTrackClip, Is.SameAs(savedLeft), "設定からの参照が切れた");
                Assert.That(settings.rightTrackClip, Is.SameAs(savedRight), "設定からの参照が切れた");
                Assert.That(Written(settings.leftTrackClip), Is.EquivalentTo(Written(savedLeft)), "設定から見たクリップが新しい中身でない");
                _settings = settings;
            }
        }

        [Test]
        public void 正規の出力を複製して手で直したコピーは再生成しても中身が変わらない()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            SaveSucceeded(Sides.Left);
            string copyPath = _workspace.Folder + "/Track_L_Tuned.anim";
            Assert.That(AssetDatabase.CopyAsset(LeftPath, copyPath), Is.True);
            AnimationClip copy = Reload(copyPath);
            EditorCurveBinding binding = Binding(LeftBindingPath, ShapeB);
            AnimationCurve curve = AnimationUtility.GetEditorCurve(copy, binding);
            curve.MoveKey(1, new Keyframe(curve.keys[1].time, 80f));
            AnimationUtility.SetEditorCurve(copy, binding, curve);
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssetIfDirty(copy);
            _settings.leftTrackClip = Reload(copyPath);
            TestWorkspace.Save(_settings);
            string copyHash = TestWorkspace.Hash(copyPath);
            string copyMeta = TestWorkspace.Hash(copyPath + ".meta");
            string copyContent = DescribeClip(Reload(copyPath));

            Use(Sides.Left, ShapeD, ShapeC);
            YakimaTankTrackClipSaveResult first = Save(Sides.Left);
            Use(Sides.Left, ShapeB);
            _recipe.left.poses[0] = Pose(0f);
            _recipe.left.useEndPose = true;
            _recipe.left.endPose = Pose(100f);
            YakimaTankTrackClipSaveResult second = Save(Sides.Left);

            AssertSucceeded(first);
            AssertSucceeded(second);
            Assert.That(second.Output(Sides.Left).Path, Is.EqualTo(LeftPath));
            Assert.That(Written(Reload(LeftPath)), Is.EquivalentTo(new[] { Key(LeftBindingPath, ShapeB) }), "正規の出力が再生成されていない（判定にならない）");
            Assert.That(TestWorkspace.Hash(copyPath), Is.EqualTo(copyHash), "コピーのファイルが変わった");
            Assert.That(TestWorkspace.Hash(copyPath + ".meta"), Is.EqualTo(copyMeta), "コピーの .meta が変わった");
            AnimationClip copyNow = Reload(copyPath);
            Assert.That(DescribeClip(copyNow), Is.EqualTo(copyContent), "コピーの中身が変わった");
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.leftTrackClip, Is.SameAs(copyNow), "設定のコピーへの参照が変わった");
        }

        [Test]
        public void 片側だけ再生成すると反対側のクリップとレシピの記録に触れず反対側の出力の所有も確かめない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            SaveSucceeded(Sides.Both);
            YakimaTankAssetIdentity rightRecord = Copy(_recipe.right.output);

            // 右の正規の出力を移す（右を作るなら、所有を確かめられずに止まる状態）。
            string movedFolder = CreateFolders(_workspace.Folder + "/Moved");
            string movedRight = movedFolder + "/Track_R.anim";
            Assert.That(AssetDatabase.MoveAsset(RightPath, movedRight), Is.Empty);
            string[] rightBefore = Snapshot(movedFolder);

            Use(Sides.Left, ShapeB, ShapeA);
            YakimaTankTrackClipSaveResult result = Save(Sides.Left);

            AssertSucceeded(result);
            Assert.That(result.Outputs.Select(output => output.Side), Is.EqualTo(new[] { Sides.Left }));
            Assert.That(File.Exists(RightPath), Is.False, "右の正規の出力を作り直した");
            Assert.That(Snapshot(movedFolder), Is.EqualTo(rightBefore), "右のクリップが変わった");
            Assert.That(_recipe.right.output.SameAs(rightRecord) && _recipe.right.output.name == rightRecord.name, Is.True, "右の所有の記録が変わった");
            _recipe = Reload(RecipePath, _recipe);
            Assert.That(_recipe.right.output.SameAs(rightRecord), Is.True, "保存したレシピの右の記録が変わった");
        }

        [TestCase("初回")]
        [TestCase("再生成")]
        public void 右の保存で失敗すると左に書いたものを戻し今回作ったアセットとフォルダを消してほかの資産に差分を残さない(string when)
        {
            PrepareFailure(when);
            YakimaTankTrackClipAssets.BeforeWriteForTests = path =>
            {
                if (path == RightPath)
                {
                    throw new InvalidOperationException("試験で右の保存を失敗させた");
                }
            };

            AssertRolledBack(when, "試験で右の保存を失敗させた");
        }

        [Test]
        public void 初回の保存に失敗しても組み立てた結果は壊れずアセットにもならず同じ結果で保存し直せる()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            YakimaTankTrackClipBuild build = Build(Sides.Both);
            string left = DescribeClip(build.Clip(Sides.Left));
            string right = DescribeClip(build.Clip(Sides.Right));
            YakimaTankTrackClipAssets.BeforeWriteForTests = path =>
            {
                if (path == RightPath)
                {
                    throw new InvalidOperationException("試験で右の保存を失敗させた");
                }
            };

            YakimaTankTrackClipSaveResult failed = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

            Assert.That(failed.Succeeded, Is.False);
            Assert.That(failed.Error, Does.Contain("試験で右の保存を失敗させた"));
            Assert.That(build.Clips.Select(clip => clip != null && !EditorUtility.IsPersistent(clip)), Is.All.True, "失敗の後に、組み立てたクリップが消えたかアセットになった");
            Assert.That(DescribeClip(build.Clip(Sides.Left)), Is.EqualTo(left), "失敗の後に、組み立てたクリップの中身が変わった");

            YakimaTankTrackClipAssets.BeforeWriteForTests = null;
            YakimaTankTrackClipSaveResult retried = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

            AssertSucceeded(retried);
            UseStored(retried);
            Assert.That(DescribeClip(Reload(LeftPath)), Is.EqualTo(left));
            Assert.That(DescribeClip(Reload(RightPath)), Is.EqualTo(right));
            Assert.That(build.Clips.Select(clip => clip != null && !EditorUtility.IsPersistent(clip)), Is.All.True, "組み立てたクリップそのものをアセットにした");
        }

        [TestCase("初回")]
        [TestCase("再生成")]
        public void 保存して読み直した右の中身が組み立てたものと違えば止めて左右とも元に戻す(string when)
        {
            PrepareFailure(when);
            bool rewritten = false;
            YakimaTankTrackClipAssets.AfterWriteForTests = path =>
            {
                if (path != RightPath)
                {
                    return;
                }

                string text = File.ReadAllText(path);
                string changed = Regex.Replace(text, @"value: 100(\r?\n)", "value: 37$1");
                rewritten = changed != text;
                File.WriteAllText(path, changed);
            };

            AssertRolledBack(when, "組み立てたクリップと違います");
            Assert.That(rewritten, Is.True, "保存したファイルを書き換えられなかった（判定にならない）");
        }

        [TestCase("初回")]
        [TestCase("再生成")]
        public void レシピを保存した後に失敗すると左右のクリップとレシピを元に戻す(string when)
        {
            PrepareFailure(when);
            YakimaTankTrackClipAssets.AfterWriteForTests = path =>
            {
                if (path == RecipePath)
                {
                    throw new InvalidOperationException("試験でレシピの保存の後に失敗させた");
                }
            };

            AssertRolledBack(when, "試験でレシピの保存の後に失敗させた");
        }

        // 記録した出力を消して、同じパスに別のクリップを新しく作る配置は試さない。同じ Editor の中では Unity が消したものと同じ GUID を振り直し、
        // 識別（GUID と local file ID）が記録と一致するので、識別では正規の出力と区別できない（SPEC §1.3 の上書きの単位は識別の一致）。
        [TestCase("記録のない側の出力先に別のクリップ")]
        [TestCase("記録した出力を移して正規のパスに別のクリップ")]
        [TestCase("レシピの置き場所に別のアセット")]
        public void 出力先にレシピが記録していないアセットがあれば何も書かずに側とパスを示して止める(string layout)
        {
            Sides sides;
            string[] mentioned;
            switch (layout)
            {
                case "記録のない側の出力先に別のクリップ":
                    Use(Sides.Right, ShapeC, ShapeD);
                    SaveSucceeded(Sides.Right);
                    CreateClipAt(LeftPath, LeftBindingPath, ShapeA);
                    Use(Sides.Left, ShapeA, ShapeB);
                    sides = Sides.Left;
                    mentioned = new[] { LeftPath };
                    break;
                case "記録した出力を移して正規のパスに別のクリップ":
                    Use(Sides.Left, ShapeA, ShapeB);
                    Use(Sides.Right, ShapeC, ShapeD);
                    SaveSucceeded(Sides.Both);
                    string moved = CreateFolders(_workspace.Folder + "/Moved") + "/Track_L.anim";
                    Assert.That(AssetDatabase.MoveAsset(LeftPath, moved), Is.Empty);
                    CreateClipAt(LeftPath, LeftBindingPath, ShapeA);
                    sides = Sides.Left;
                    mentioned = new[] { LeftPath, moved };
                    break;
                case "レシピの置き場所に別のアセット":
                    CreateClipAt(RecipePath, LeftBindingPath, ShapeA);
                    Use(Sides.Left, ShapeA, ShapeB);
                    Use(Sides.Right, ShapeC, ShapeD);
                    sides = Sides.Both;
                    mentioned = new[] { RecipePath };
                    break;
                default:
                    Assert.Fail("試験の入力の誤り: " + layout);
                    return;
            }

            AssertStoppedWithoutWriting(sides, new[] { (sides, Problem.OutputOccupied, mentioned) });
        }

        [TestCase("レシピを消した")]
        [TestCase("記録した出力を移した")]
        [TestCase("レシピを移した")]
        [TestCase("レシピがあるのに新しいレシピで作った")]
        public void 所有を確かめられなければ何も書かずにパスを示して止める(string layout)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            SaveSucceeded(Sides.Both);
            (Sides sides, Problem problem, string[] mentioned)[] expected;
            switch (layout)
            {
                case "レシピを消した":
                    Assert.That(AssetDatabase.DeleteAsset(RecipePath), Is.True);
                    NewRecipe();
                    expected = new[]
                    {
                        (Sides.Left, Problem.OwnershipUnknown, new[] { LeftPath, RecipePath }),
                        (Sides.Right, Problem.OwnershipUnknown, new[] { RightPath, RecipePath })
                    };
                    break;
                case "記録した出力を移した":
                    string moved = CreateFolders(_workspace.Folder + "/Moved") + "/Track_L.anim";
                    Assert.That(AssetDatabase.MoveAsset(LeftPath, moved), Is.Empty);
                    expected = new[] { (Sides.Left, Problem.OwnershipUnknown, new[] { LeftPath, moved }) };
                    break;
                case "レシピを移した":
                    string movedRecipe = CreateFolders(_workspace.Folder + "/Elsewhere") + "/TrackRecipe.asset";
                    Assert.That(AssetDatabase.MoveAsset(RecipePath, movedRecipe), Is.Empty);
                    _recipe = AssetDatabase.LoadAssetAtPath<YakimaTankTrackClipRecipe>(movedRecipe);
                    expected = new[] { (Sides.Both, Problem.OwnershipUnknown, new[] { RecipePath, movedRecipe }) };
                    break;
                case "レシピがあるのに新しいレシピで作った":
                    NewRecipe();
                    expected = new[] { (Sides.Both, Problem.OwnershipUnknown, new[] { RecipePath }) };
                    break;
                default:
                    Assert.Fail("試験の入力の誤り: " + layout);
                    return;
            }

            AssertStoppedWithoutWriting(layout == "記録した出力を移した" ? Sides.Left : Sides.Both, expected);

            void NewRecipe()
            {
                _recipe = YakimaTankTrackClipRecipe.CreateFor(_settings);
                Use(Sides.Left, ShapeA, ShapeB);
                Use(Sides.Right, ShapeC, ShapeD);
            }
        }

        [Test]
        public void 記録した出力が消えていれば正規のパスに新しく作り所有の記録を付け替える()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            SaveSucceeded(Sides.Both);
            Assert.That(AssetDatabase.DeleteAsset(LeftPath), Is.True);

            YakimaTankTrackClipSaveResult result = Save(Sides.Left);

            // 新しいクリップの GUID が消したものと違うかは比べない。同じ Editor の中では、Unity が同じパスに同じ GUID を振り直す。
            AssertSucceeded(result);
            Assert.That(result.Output(Sides.Left).Write, Is.EqualTo(YakimaTankTrackClipWrite.Create));
            AnimationClip created = Reload(LeftPath);
            Assert.That(_recipe.left.output.SameAs(YakimaTankAssetIdentity.Of(created)), Is.True, "記録を付け替えていない");
        }

        [Test]
        public void 別の設定の同じ名前のモデルの出力とレシピには成功しても失敗しても触れない()
        {
            var other = new TestWorkspace();
            _others.Add(other);
            YakimaTankSetupSettingsV0_8 otherSettings = CreateTrackedSettings(other);
            Assert.That(otherSettings.modelPrefab.name, Is.EqualTo(_settings.modelPrefab.name), "同じ名前のモデルでない（判定にならない）");
            Assert.That(otherSettings.name, Is.EqualTo(_settings.name), "同じ名前の設定でない（判定にならない）");
            YakimaTankTrackClipRecipe otherRecipe = YakimaTankTrackClipRecipe.CreateFor(otherSettings);
            foreach (Sides side in new[] { Sides.Left, Sides.Right })
            {
                otherRecipe.Side(side).UseShapes(AllShapes);
                YakimaTankTrackClipGenerator.Confirm(otherSettings, otherRecipe, side);
            }

            YakimaTankTrackClipBuild otherBuild = YakimaTankTrackClipGenerator.Build(otherSettings, otherRecipe, Sides.Both);
            _builds.Add(otherBuild);
            YakimaTankTrackClipSaveResult saved = YakimaTankTrackClipAssets.Save(otherSettings, otherRecipe, otherBuild, Root);
            AssertSucceeded(saved);
            Object.DestroyImmediate(otherRecipe);
            otherRecipe = saved.Recipe;
            string otherFolder = YakimaTankTrackClipRecipe.FolderFor(otherSettings, Root);
            Assert.That(otherFolder, Is.Not.EqualTo(YakimaTankTrackClipRecipe.FolderFor(_settings, Root)));
            string[] otherBefore = Snapshot(other.Folder, otherFolder);
            string otherRecipeJson = EditorJsonUtility.ToJson(otherRecipe);

            Assert.That(YakimaTankTrackClipAssets.Plan(_settings, otherRecipe, Sides.Both, Root).Diagnostics.Select(diagnostic => diagnostic.Problem),
                Is.EqualTo(new[] { Problem.NotOwner }), "別の設定のレシピで、この設定の出力を確かめた");

            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            YakimaTankTrackClipSaveResult first = SaveSucceeded(Sides.Both);
            Assert.That(Snapshot(other.Folder, otherFolder), Is.EqualTo(otherBefore), "初回で別の設定の資産が変わった");

            Use(Sides.Left, ShapeD, ShapeC);
            SaveSucceeded(Sides.Both);
            Assert.That(Snapshot(other.Folder, otherFolder), Is.EqualTo(otherBefore), "再生成で別の設定の資産が変わった");

            YakimaTankTrackClipAssets.BeforeWriteForTests = path =>
            {
                if (path == RightPath)
                {
                    throw new InvalidOperationException("試験で右の保存を失敗させた");
                }
            };
            Use(Sides.Left, ShapeA, ShapeC);
            Use(Sides.Right, ShapeB, ShapeD);
            Assert.That(Save(Sides.Both).Succeeded, Is.False);
            Assert.That(Snapshot(other.Folder, otherFolder), Is.EqualTo(otherBefore), "失敗で別の設定の資産が変わった");

            Assert.That(EditorJsonUtility.ToJson(otherRecipe), Is.EqualTo(otherRecipeJson), "別の設定のレシピが変わった");
            foreach (YakimaTankTrackClipOutput output in first.Outputs)
            {
                Assert.That(Ids(Reload(output.Path)).guid, Is.Not.EqualTo(Ids(Reload(YakimaTankTrackClipAssets.ClipPathFor(otherSettings, output.Side, Root))).guid));
            }
        }

        [TestCase("元のモデルを外した", Problem.NoModel, Sides.Both, "元のモデルがありません")]
        [TestCase("クリップが消えた", Problem.ClipMismatch, Sides.Left, "クリップがありません")]
        [TestCase("対象を空にした", Problem.BindingUnresolved, Sides.Left, "（なし）")]
        public void 組み立てた後にモデルと対象とクリップが変わると書く直前の突き合わせで止めて何も書かない(string change, Problem problem, Sides sides, string mentioned)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            SaveSucceeded(Sides.Both);
            Use(Sides.Left, ShapeB, ShapeA);
            YakimaTankTrackClipBuild build = Build(Sides.Both);
            switch (change)
            {
                case "元のモデルを外した":
                    _settings.modelPrefab = null;
                    break;
                case "クリップが消えた":
                    Object.DestroyImmediate(build.Clip(Sides.Left));
                    break;
                case "対象を空にした":
                    _settings.leftTrackTarget = null;
                    break;
                default:
                    Assert.Fail("試験の入力の誤り: " + change);
                    break;
            }

            string[] before = Snapshot();
            string recipeBefore = EditorJsonUtility.ToJson(_recipe);

            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

            AssertNotWritten(result);
            Assert.That(result.Diagnostics, Has.Count.EqualTo(1), string.Join("\n", result.Diagnostics));
            Assert.That(result.Diagnostics[0].Problem, Is.EqualTo(problem), result.Diagnostics[0].ToString());
            Assert.That(result.Diagnostics[0].Sides, Is.EqualTo(sides), result.Diagnostics[0].ToString());
            Assert.That(result.Diagnostics[0].Message, Does.Contain(mentioned));
            Assert.That(Snapshot(), Is.EqualTo(before));
            Assert.That(EditorJsonUtility.ToJson(_recipe), Is.EqualTo(recipeBefore), "レシピを書き換えた");
        }

        /// <summary>初回なら何もない状態、再生成なら左右を一度保存した後で、左右のシェイプとポーズを変える。</summary>
        private void PrepareFailure(string when)
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);
            Use(Sides.Right, ShapeA, ShapeB, ShapeC, ShapeD);
            if (when == "再生成")
            {
                SaveSucceeded(Sides.Both);
            }

            Use(Sides.Left, ShapeB, ShapeA);
            Use(Sides.Right, ShapeD, ShapeC);
        }

        /// <summary>
        /// 左右を保存し、失敗して、ファイル（.meta とフォルダを含む）・メモリのクリップ・レシピが保存の前と同じに戻ったことを確かめる。
        /// 初回なら、今回作ったフォルダも残らず、渡した新しいレシピは保存されない。
        /// </summary>
        private void AssertRolledBack(string when, string error)
        {
            YakimaTankTrackClipBuild build = Build(Sides.Both);
            string[] before = Snapshot();
            string recipeBefore = EditorJsonUtility.ToJson(_recipe);
            string leftBefore = when == "再生成" ? DescribeClip(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)) : null;
            string rightBefore = when == "再生成" ? DescribeClip(AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath)) : null;

            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
            Assert.That(result.Error, Does.Contain(error));
            Assert.That(result.Error, Does.Not.Contain("元に戻せなかった"));
            Assert.That(result.Outputs, Is.Empty);
            Assert.That(result.Recipe, Is.Null);
            Assert.That(Snapshot(), Is.EqualTo(before), "ファイルかフォルダが保存の前と違う");
            Assert.That(_recipe != null, Is.True, "渡したレシピが消えた");
            Assert.That(EditorJsonUtility.ToJson(_recipe), Is.EqualTo(recipeBefore), "メモリのレシピ（まだ保存していない入力を含む）が保存の前と違う");
            if (when == "再生成")
            {
                Assert.That(DescribeClip(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)), Is.EqualTo(leftBefore), "メモリの左のクリップが戻っていない");
                Assert.That(DescribeClip(AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath)), Is.EqualTo(rightBefore), "メモリの右のクリップが戻っていない");
                Assert.That(DescribeClip(Reload(LeftPath)), Is.EqualTo(leftBefore), "左のクリップのファイルが戻っていない");
            }
            else
            {
                Assert.That(AssetDatabase.IsValidFolder(Root), Is.False, "今回作ったフォルダが残った");
                Assert.That(EditorUtility.IsPersistent(_recipe), Is.False, "渡した新しいレシピを保存した");
            }
        }

        private void AssertStoppedWithoutWriting(Sides sides, (Sides sides, Problem problem, string[] mentioned)[] expected)
        {
            YakimaTankTrackClipBuild build = Build(sides);
            string[] before = Snapshot();
            string recipeBefore = EditorJsonUtility.ToJson(_recipe);

            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Save(_settings, _recipe, build, Root);

            AssertNotWritten(result);
            Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Sides, diagnostic.Problem)), Is.EqualTo(expected.Select(item => (item.sides, item.problem))),
                string.Join("\n", result.Diagnostics));
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.That(result.Diagnostics[i].Message, Does.Contain(YakimaTankTrackClipGenerator.Label(expected[i].sides)));
                foreach (string text in expected[i].mentioned)
                {
                    Assert.That(result.Diagnostics[i].Message, Does.Contain(text));
                }
            }

            Assert.That(Snapshot(), Is.EqualTo(before), "止めたのにファイルかフォルダが変わった");
            Assert.That(EditorJsonUtility.ToJson(_recipe), Is.EqualTo(recipeBefore), "止めたのにレシピを書き換えた");
        }

        private static void AssertNotWritten(YakimaTankTrackClipSaveResult result)
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Outputs, Is.Empty);
            Assert.That(result.Recipe, Is.Null);
        }

        private static void AssertSucceeded(YakimaTankTrackClipSaveResult result)
        {
            Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Outputs, Is.Not.Empty);
            Assert.That(result.Recipe, Is.Not.Null);
            Assert.That(EditorUtility.IsPersistent(result.Recipe), Is.True);
        }

        private void Use(Sides side, params string[] shapes)
        {
            _recipe.Side(side).UseShapes(shapes);
            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, side);
        }

        private YakimaTankTrackClipBuild Build(Sides sides)
        {
            YakimaTankTrackClipBuild build = YakimaTankTrackClipGenerator.Build(_settings, _recipe, sides);
            _builds.Add(build);
            Assert.That(build.Diagnostics, Is.Empty, string.Join("\n", build.Diagnostics));
            return build;
        }

        private YakimaTankTrackClipSaveResult Save(Sides sides)
        {
            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Save(_settings, _recipe, Build(sides), Root);
            if (result.Succeeded)
            {
                UseStored(result);
            }

            return result;
        }

        /// <summary>保存して、以後は保存したレシピを使う（新しいレシピは保存されず、写しが保存されるため）。</summary>
        private YakimaTankTrackClipSaveResult SaveSucceeded(Sides sides)
        {
            YakimaTankTrackClipSaveResult result = Save(sides);
            AssertSucceeded(result);
            return result;
        }

        private void UseStored(YakimaTankTrackClipSaveResult result)
        {
            if (result.Recipe != _recipe && !EditorUtility.IsPersistent(_recipe))
            {
                Object.DestroyImmediate(_recipe);
            }

            _recipe = result.Recipe;
        }

        /// <summary>一時のフォルダ（と指定したフォルダ）の下の、すべてのファイルのハッシュとフォルダの一覧。</summary>
        private string[] Snapshot(params string[] folders)
        {
            return (folders.Length == 0 ? new[] { _workspace.Folder } : folders)
                .Where(Directory.Exists)
                .SelectMany(folder => Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories))
                .Select(entry => entry.Replace('\\', '/'))
                .Select(entry => Directory.Exists(entry) ? entry + "/" : entry + " " + TestWorkspace.Hash(entry))
                .OrderBy(line => line, StringComparer.Ordinal)
                .ToArray();
        }

        private static AnimationClip Reload(string path)
        {
            Resources.UnloadAsset(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        /// <summary>保存したレシピをファイルから読み直す（メモリのレシピは捨てる）。</summary>
        private static YakimaTankTrackClipRecipe Reload(string path, YakimaTankTrackClipRecipe loaded)
        {
            Resources.UnloadAsset(loaded);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<YakimaTankTrackClipRecipe>(path);
        }

        private static (string guid, long localId) Ids(Object asset)
        {
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId), Is.True);
            return (guid, localId);
        }

        private static YakimaTankAssetIdentity Copy(YakimaTankAssetIdentity identity)
        {
            return new YakimaTankAssetIdentity { guid = identity.guid, localId = identity.localId, name = identity.name };
        }

        private static string DescribeClip(AnimationClip clip)
        {
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            IEnumerable<string> curves = AnimationUtility.GetCurveBindings(clip).OrderBy(Key, StringComparer.Ordinal).Select(binding =>
            {
                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                return Key(binding) + ": " + string.Join(" ", curve.keys.Select((key, i) =>
                    $"({key.time:R},{key.value:R},{key.inTangent:R},{key.outTangent:R},{key.inWeight:R},{key.outWeight:R},{key.weightedMode}," +
                    $"{AnimationUtility.GetKeyLeftTangentMode(curve, i)},{AnimationUtility.GetKeyRightTangentMode(curve, i)})"));
            });
            return $"{clip.name} 長さ {clip.length:R} {clip.frameRate:R}fps legacy {clip.legacy} loop {settings.loopTime} wrap {clip.wrapMode} " +
                   $"events {AnimationUtility.GetAnimationEvents(clip).Length} refs {AnimationUtility.GetObjectReferenceCurveBindings(clip).Length}\n" +
                   string.Join("\n", curves);
        }

        private static YakimaTankTrackClipPose Pose(params float[] weights)
        {
            return new YakimaTankTrackClipPose { weights = weights.ToList() };
        }

        private static EditorCurveBinding Binding(string path, string shape)
        {
            return EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shape);
        }

        private static string Key(EditorCurveBinding binding)
        {
            return $"{binding.path}|{binding.type?.FullName}|{binding.propertyName}|{binding.isPPtrCurve}";
        }

        private static string Key(string path, string shape)
        {
            return Key(Binding(path, shape));
        }

        private static string[] Written(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)).Select(Key).ToArray();
        }

        /// <summary>利用者が自分で置いたクリップ（パスのフォルダがなければ作る）。</summary>
        private static void CreateClipAt(string path, string bindingPath, string shape)
        {
            CreateFolders(Path.GetDirectoryName(path)?.Replace('\\', '/'));
            var clip = new AnimationClip { name = Path.GetFileNameWithoutExtension(path) };
            AnimationUtility.SetEditorCurve(clip, Binding(bindingPath, shape), AnimationCurve.Linear(0f, 0f, 1f, 100f));
            AssetDatabase.CreateAsset(clip, path);
        }

        private static string CreateFolders(string folder)
        {
            if (!AssetDatabase.IsValidFolder(folder))
            {
                int slash = folder.LastIndexOf('/');
                CreateFolders(folder.Substring(0, slash));
                AssetDatabase.CreateFolder(folder.Substring(0, slash), folder.Substring(slash + 1));
            }

            return folder;
        }

        /// <summary>
        /// TestWorkspace の演出の部位のある戦車（名前は TrackedTank）の左右の履帯に、4 つのシェイプを持つ別々のメッシュを付け（E2・E3 と同じ）、
        /// 左右の履帯を対象にした設定（名前は Settings）を保存する。E5 の適用の試験も同じものを使う。
        /// </summary>
        internal static YakimaTankSetupSettingsV0_8 CreateTrackedSettings(TestWorkspace workspace)
        {
            const string name = "TrackedTank";
            GameObject model = workspace.CreateModel(name, withEffectParts: true);
            string path = AssetDatabase.GetAssetPath(model);
            Mesh left = CreateMesh(workspace, name + "LeftMesh");
            Mesh right = CreateMesh(workspace, name + "RightMesh");
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                contents.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = left;
                contents.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = right;
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            YakimaTankSetupSettingsV0_8 settings = workspace.CreateSettings(model);
            settings.leftTrackTarget = model.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>();
            settings.rightTrackTarget = model.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>();
            TestWorkspace.Save(settings);
            return settings;
        }

        private static Mesh CreateMesh(TestWorkspace workspace, string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, new Vector3(0.1f, 0f, 0f), new Vector3(0f, 0.1f, 0f) };
            mesh.triangles = new[] { 0, 1, 2 };
            Vector3[] delta = Enumerable.Repeat(Vector3.forward * 0.01f, mesh.vertexCount).ToArray();
            foreach (string shape in AllShapes)
            {
                mesh.AddBlendShapeFrame(shape, 100f, delta, null, null);
            }

            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, workspace.Folder + "/" + name + ".asset");
            return mesh;
        }
    }
}
