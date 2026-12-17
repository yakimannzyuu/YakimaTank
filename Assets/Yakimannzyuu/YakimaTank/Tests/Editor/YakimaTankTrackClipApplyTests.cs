using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Problem = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackClipProblem;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// #17 E5：選んだ側のクリップの組み立て・正規の出力への保存・設定への Writer での適用（左右のクリップの参照と周期）・読み直しの確かめを、1 つの操作にする。
    /// モデルと設定は E4 と同じ合成のもの（<see cref="YakimaTankTrackClipAssetTests.CreateTrackedSettings"/>）。出力の置き場所は試験の一時のフォルダの下。
    /// 「差分 0 件」は、一時のフォルダの下のすべてのファイル（設定・クリップ・レシピと .meta）のバイトとフォルダの一覧と、メモリの設定とレシピで比べる。
    /// </summary>
    public class YakimaTankTrackClipApplyTests
    {
        private const string ShapeA = "Track A";
        private const string ShapeB = "Track.B";
        private const string ShapeC = "C";
        private const string ShapeD = "D";
        private const string LeftBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.LeftTrackPath;
        private const string RightBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.RightTrackPath;

        private TestWorkspace _workspace;
        private YakimaTankSetupSettingsV0_8 _settings;
        private YakimaTankTrackClipRecipe _recipe;

        private string Root => _workspace.Folder + "/TrackClips";

        private string LeftPath => YakimaTankTrackClipAssets.ClipPathFor(_settings, Sides.Left, Root);

        private string RightPath => YakimaTankTrackClipAssets.ClipPathFor(_settings, Sides.Right, Root);

        private string RecipePath => YakimaTankTrackClipRecipe.PathFor(_settings, Root);

        private string SettingsPath => AssetDatabase.GetAssetPath(_settings);

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _settings = YakimaTankTrackClipAssetTests.CreateTrackedSettings(_workspace);
            _recipe = YakimaTankTrackClipRecipe.CreateFor(_settings);
        }

        // 車両の生成（版 6 の試験）は UdonSharp の後の処理を delayCall に積むので、それが走ってからフォルダを消す。
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            YakimaTankTrackClipAssets.BeforeWriteForTests = null;
            YakimaTankTrackClipAssets.AfterWriteForTests = null;
            YakimaTankTrackClipAssets.BeforeSettingsWriteForTests = null;
            if (_recipe != null && !EditorUtility.IsPersistent(_recipe))
            {
                Object.DestroyImmediate(_recipe);
            }

            yield return TestWorkspace.WaitForDelayCalls();
            _workspace.Dispose();
        }

        [Test]
        public void 左右を作ると正規の出力の参照と確かめた周期を設定に書き読み直しても同じでほかの項目は変えずレシピに所有を記録する()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            SkinnedMeshRenderer leftTarget = _settings.leftTrackTarget;
            SkinnedMeshRenderer rightTarget = _settings.rightTrackTarget;
            (AnimationClip, AnimationClip, float, float) trackBefore = TrackValues(_settings);
            string settingsBefore = EditorJsonUtility.ToJson(_settings);

            YakimaTankTrackClipSaveResult result = Apply(Request(Sides.Both, 1.5f, 2.5f));

            AssertSucceeded(result);
            Assert.That(result.Outputs.Select(output => (output.Side, output.Path)), Is.EqualTo(new[] { (Sides.Left, LeftPath), (Sides.Right, RightPath) }));
            _settings = TestWorkspace.Reload(_settings);
            AnimationClip left = AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath);
            AnimationClip right = AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath);
            Assert.That(_settings.leftTrackClip, Is.SameAs(left), "読み直した設定の左のクリップ");
            Assert.That(_settings.rightTrackClip, Is.SameAs(right), "読み直した設定の右のクリップ");
            Assert.That(_settings.leftTrackCycleMeters, Is.EqualTo(1.5f));
            Assert.That(_settings.rightTrackCycleMeters, Is.EqualTo(2.5f));
            Assert.That(_settings.leftTrackTarget, Is.SameAs(leftTarget), "対象は変えない（手順1 が正本）");
            Assert.That(_settings.rightTrackTarget, Is.SameAs(rightTarget), "対象は変えない（手順1 が正本）");
            Assert.That(JsonWithTrackValues(_settings, trackBefore), Is.EqualTo(settingsBefore), "クリップと周期のほかの項目が変わった");

            Assert.That(AssetDatabase.GetAssetPath(_recipe), Is.EqualTo(RecipePath));
            Assert.That(_recipe.left.output.SameAs(YakimaTankAssetIdentity.Of(left)), Is.True, "左の所有を記録していない");
            Assert.That(_recipe.right.output.SameAs(YakimaTankAssetIdentity.Of(right)), Is.True, "右の所有を記録していない");
            Assert.That(_recipe.left.shapes, Is.EqualTo(new[] { ShapeA, ShapeB }), "レシピの入力を保存していない");
        }

        [Test]
        public void 保存したレシピを読み直して同じ側を適用し直すとクリップのGUIDと設定の参照を保ち周期だけを新しくする()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            AssertSucceeded(Apply(Request(Sides.Both, 1.5f, 2.5f)));
            (string guid, long localId) leftIds = Ids(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath));
            (string guid, long localId) rightIds = Ids(AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath));

            // Editor を開き直したときのように、メモリのレシピを捨てて、設定のフォルダから見つけ直す。
            Resources.UnloadAsset(_recipe);
            _settings = TestWorkspace.Reload(_settings);
            _recipe = YakimaTankTrackClipRecipe.Find(_settings, Root);
            Assert.That(_recipe, Is.Not.Null, "保存したレシピが見つからない");
            _recipe.left.UseShapes(new[] { ShapeB, ShapeA });

            YakimaTankTrackClipSaveResult result = Apply(Request(Sides.Both, 0.8f, 2.5f));

            AssertSucceeded(result);
            Assert.That(result.Outputs.Select(output => output.Write), Is.All.EqualTo(YakimaTankTrackClipWrite.Overwrite));
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(Ids(_settings.leftTrackClip), Is.EqualTo(leftIds), "左のクリップの GUID か local file ID が変わった");
            Assert.That(Ids(_settings.rightTrackClip), Is.EqualTo(rightIds), "右のクリップの GUID か local file ID が変わった");
            Assert.That(_settings.leftTrackCycleMeters, Is.EqualTo(0.8f));
            Assert.That(_settings.rightTrackCycleMeters, Is.EqualTo(2.5f));
            Assert.That(AnimationUtility.GetCurveBindings(_settings.leftTrackClip).Select(binding => binding.propertyName),
                Is.EquivalentTo(new[] { "blendShape." + ShapeB, "blendShape." + ShapeA }));
        }

        [Test]
        public void 片側だけ作ると反対側の手作りのクリップの参照と周期と対象を残し反対側の出力を作らない()
        {
            string handmadePath = _workspace.Folder + "/Handmade_R.anim";
            var handmade = new AnimationClip { name = "Handmade_R" };
            AnimationUtility.SetEditorCurve(handmade,
                EditorCurveBinding.FloatCurve(RightBindingPath, typeof(SkinnedMeshRenderer), "blendShape." + ShapeC), AnimationCurve.Linear(0f, 0f, 1f, 100f));
            AssetDatabase.CreateAsset(handmade, handmadePath);
            _settings.rightTrackClip = handmade;
            _settings.rightTrackCycleMeters = 2.5f;
            TestWorkspace.Save(_settings);
            SkinnedMeshRenderer rightTarget = _settings.rightTrackTarget;
            string handmadeHash = TestWorkspace.Hash(handmadePath);
            Use(Sides.Left, ShapeA, ShapeB);

            // 作らない側の周期の入力は使わない（画面の値が設定と違っていても、右は書かない）。
            YakimaTankTrackClipSaveResult result = Apply(Request(Sides.Left, 1.5f, 7f));

            AssertSucceeded(result);
            Assert.That(result.Outputs.Select(output => output.Side), Is.EqualTo(new[] { Sides.Left }));
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.leftTrackClip, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)));
            Assert.That(_settings.leftTrackCycleMeters, Is.EqualTo(1.5f));
            Assert.That(_settings.rightTrackClip, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(handmadePath)), "右の手作りのクリップの参照が変わった");
            Assert.That(_settings.rightTrackCycleMeters, Is.EqualTo(2.5f), "右の周期が変わった");
            Assert.That(_settings.rightTrackTarget, Is.SameAs(rightTarget), "右の対象が変わった");
            Assert.That(TestWorkspace.Hash(handmadePath), Is.EqualTo(handmadeHash), "右の手作りのクリップのファイルが変わった");
            Assert.That(File.Exists(RightPath), Is.False, "右の正規の出力を作った");
            Assert.That(_recipe.right.output.guid, Is.Empty, "右の所有を記録した");
        }

        [TestCase("右だけ外す")]
        [TestCase("左を作り右を外す")]
        public void 明示的に外した側は設定の参照だけを空にし周期と対象と正規の出力とその所有の記録を残す(string how)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            AssertSucceeded(Apply(Request(Sides.Both, 1.5f, 2.5f)));
            AnimationClip leftBefore = AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath);
            (string guid, long localId) rightIds = Ids(AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath));
            string rightHash = TestWorkspace.Hash(RightPath);
            var rightRecord = new YakimaTankAssetIdentity { guid = _recipe.right.output.guid, localId = _recipe.right.output.localId };
            SkinnedMeshRenderer rightTarget = _settings.rightTrackTarget;
            string recipeHash = TestWorkspace.Hash(RecipePath);

            YakimaTankTrackClipSaveResult result;
            if (how == "右だけ外す")
            {
                // 外すだけなら、レシピは要らない。
                result = YakimaTankTrackClipAssets.Apply(_settings, null, Request(Sides.None, 9f, 9f, clear: Sides.Right), Root);
                AssertSucceeded(result, withRecipe: false);
                Assert.That(result.Outputs, Is.Empty);
                Assert.That(TestWorkspace.Hash(RecipePath), Is.EqualTo(recipeHash), "外すだけでレシピを書いた");
            }
            else
            {
                Use(Sides.Left, ShapeB, ShapeA);
                result = Apply(Request(Sides.Left, 0.75f, 9f, clear: Sides.Right));
                AssertSucceeded(result);
                Assert.That(result.Outputs.Select(output => output.Side), Is.EqualTo(new[] { Sides.Left }));
            }

            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.rightTrackClip == null, Is.True, "右の参照が残った");
            Assert.That(_settings.rightTrackCycleMeters, Is.EqualTo(2.5f), "右の周期が変わった");
            Assert.That(_settings.rightTrackTarget, Is.SameAs(rightTarget), "右の対象が変わった");
            Assert.That(_settings.leftTrackClip, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)));
            Assert.That(_settings.leftTrackCycleMeters, Is.EqualTo(how == "右だけ外す" ? 1.5f : 0.75f));
            Assert.That(Ids(_settings.leftTrackClip), Is.EqualTo(Ids(leftBefore)), "左のクリップの GUID が変わった");
            Assert.That(TestWorkspace.Hash(RightPath), Is.EqualTo(rightHash), "外した右の正規の出力が変わったか消えた");
            Assert.That(_recipe.right.output.SameAs(rightRecord), Is.True, "外した右の所有の記録が変わった");

            // 所有の記録が残っているので、右を作り直すと同じ正規の出力を上書きする。
            YakimaTankTrackClipSaveResult again = Apply(Request(Sides.Right, 1.5f, 3f));

            AssertSucceeded(again);
            Assert.That(again.Output(Sides.Right).Write, Is.EqualTo(YakimaTankTrackClipWrite.Overwrite));
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(Ids(_settings.rightTrackClip), Is.EqualTo(rightIds), "作り直した右の GUID が変わった");
            Assert.That(_settings.rightTrackCycleMeters, Is.EqualTo(3f));
        }

        [Test]
        public void 反対側を外しながら作るときは外す側に割り当て済みのクリップと書き込み先が重なっても止めずに作り外す側の参照を空にする()
        {
            string handmadePath = _workspace.Folder + "/Handmade_R.anim";
            var handmade = new AnimationClip { name = "Handmade_R" };
            AnimationUtility.SetEditorCurve(handmade,
                EditorCurveBinding.FloatCurve(LeftBindingPath, typeof(SkinnedMeshRenderer), "blendShape." + ShapeA), AnimationCurve.Linear(0f, 0f, 1f, 100f));
            AssetDatabase.CreateAsset(handmade, handmadePath);
            _settings.rightTrackClip = handmade;
            TestWorkspace.Save(_settings);
            string handmadeHash = TestWorkspace.Hash(handmadePath);
            Use(Sides.Left, ShapeA, ShapeB);
            string[] before = Snapshot();

            // 右を残すなら、右の手作りのクリップが左のシェイプも書くので止まる。
            YakimaTankTrackClipSaveResult kept = Apply(Request(Sides.Left, 1.5f, 9f));

            AssertNotWritten(kept);
            Assert.That(kept.Diagnostics.Select(diagnostic => diagnostic.Problem), Is.EqualTo(new[] { Problem.DuplicateBinding }), string.Join("\n", kept.Diagnostics));
            Assert.That(Snapshot(), Is.EqualTo(before), "止めたのにファイルかフォルダが変わった");

            YakimaTankTrackClipSaveResult result = Apply(Request(Sides.Left, 1.5f, 9f, clear: Sides.Right));

            AssertSucceeded(result);
            Assert.That(result.Outputs.Select(output => output.Side), Is.EqualTo(new[] { Sides.Left }));
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.leftTrackClip, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)));
            Assert.That(_settings.rightTrackClip == null, Is.True, "右の参照が残った");
            Assert.That(TestWorkspace.Hash(handmadePath), Is.EqualTo(handmadeHash), "外した右の手作りのクリップのファイルが変わった");
            Assert.That(File.Exists(RightPath), Is.False, "右の正規の出力を作った");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        [TestCase(0f)]
        [TestCase(-1f)]
        public void 作る側の周期が有限の正の数でなければ何も書かずに側を示して止める(float cycle)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            AssertSucceeded(Apply(Request(Sides.Both, 1.5f, 2.5f)));
            Use(Sides.Left, ShapeB, ShapeA);
            string[] before = Snapshot();
            string settingsBefore = EditorJsonUtility.ToJson(_settings);
            string recipeBefore = EditorJsonUtility.ToJson(_recipe);

            YakimaTankTrackClipSaveResult result = Apply(Request(Sides.Both, cycle, 2.5f));

            AssertNotWritten(result);
            Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Sides, diagnostic.Problem)), Is.EqualTo(new[] { (Sides.Left, Problem.InvalidCycle) }),
                string.Join("\n", result.Diagnostics));
            Assert.That(result.Diagnostics[0].Message, Does.Contain("左の周期"));
            Assert.That(Snapshot(), Is.EqualTo(before), "止めたのにファイルかフォルダが変わった");
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(settingsBefore), "止めたのにメモリの設定が変わった");
            Assert.That(EditorJsonUtility.ToJson(_recipe), Is.EqualTo(recipeBefore), "止めたのにレシピが変わった");
        }

        [Test]
        public void 周期の誤りと組み立ての誤りは一度に返し何も書かない()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            _recipe.right.UseShapes(new[] { ShapeC });
            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, Sides.Right);
            string[] before = Snapshot();

            YakimaTankTrackClipSaveResult result = Apply(Request(Sides.Both, -1f, 2.5f));

            AssertNotWritten(result);
            Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Sides, diagnostic.Problem)),
                Is.EquivalentTo(new[] { (Sides.Left, Problem.InvalidCycle), (Sides.Right, Problem.TooFewPoses) }), string.Join("\n", result.Diagnostics));
            Assert.That(Snapshot(), Is.EqualTo(before));
        }

        [TestCase("初回")]
        [TestCase("再生成")]
        public void Writerが断るとクリップと設定とレシピを元に戻し同じ頼みで適用し直すと出力は一組だけになる(string when)
        {
            PrepareFailure(when);
            YakimaTankTrackClipAssets.BeforeSettingsWriteForTests = request => request.Values[nameof(YakimaTankSetupSettingsV0_8.schemaVersion)] = 1;

            AssertRolledBack(when, "書けない値です: schemaVersion");

            YakimaTankTrackClipAssets.BeforeSettingsWriteForTests = null;
            AssertSucceeded(Apply(Request(Sides.Both, 1.25f, 2.25f)));
            string folder = YakimaTankTrackClipRecipe.FolderFor(_settings, Root);
            Assert.That(Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Select(entry => entry.Replace('\\', '/').Substring(folder.Length + 1)),
                Is.EquivalentTo(new[] { "Editor", "Editor.meta", "Editor/TrackRecipe.asset", "Editor/TrackRecipe.asset.meta", "Track_L.anim", "Track_L.anim.meta", "Track_R.anim", "Track_R.anim.meta" }),
                "適用し直した後に、余分な出力か片割れが残った");
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.leftTrackClip, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)));
            Assert.That(_settings.rightTrackCycleMeters, Is.EqualTo(2.25f));
        }

        [TestCase("初回")]
        [TestCase("再生成")]
        public void 設定に書いた後にレシピの保存で失敗するとクリップと設定とレシピを元に戻す(string when)
        {
            PrepareFailure(when);
            string settingsHash = TestWorkspace.Hash(SettingsPath);
            bool settingsWritten = false;
            YakimaTankTrackClipAssets.BeforeWriteForTests = path =>
            {
                if (path == RecipePath)
                {
                    settingsWritten = TestWorkspace.Hash(SettingsPath) != settingsHash;
                    throw new InvalidOperationException("試験でレシピの保存を失敗させた");
                }
            };

            AssertRolledBack(when, "試験でレシピの保存を失敗させた");
            Assert.That(settingsWritten, Is.True, "レシピの保存の前に設定を書いていない（判定にならない）");
        }

        [Test]
        public void 片側を作り反対側を外す適用が設定に書いた後に失敗すると外した側の参照も元に戻す()
        {
            PrepareFailure("再生成");
            AnimationClip right = AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath);
            bool rightCleared = false;
            YakimaTankTrackClipAssets.BeforeWriteForTests = path =>
            {
                if (path == RecipePath)
                {
                    rightCleared = _settings.rightTrackClip == null;
                    throw new InvalidOperationException("試験でレシピの保存を失敗させた");
                }
            };

            AssertRolledBack("再生成", "試験でレシピの保存を失敗させた", Request(Sides.Left, 1.25f, 9f, clear: Sides.Right));

            Assert.That(rightCleared, Is.True, "レシピの保存の前に右の参照を外していない（判定にならない）");
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.rightTrackClip, Is.SameAs(right), "外した右の参照が戻らない");
        }

        [Test]
        public void 設定を書いて読み直した周期が頼んだものと違えば止めて元に戻す()
        {
            PrepareFailure("再生成");
            bool rewritten = false;
            YakimaTankTrackClipAssets.AfterWriteForTests = path =>
            {
                if (path != SettingsPath)
                {
                    return;
                }

                string[] lines = File.ReadAllLines(path);
                string[] changed = lines.Select(line => TestWorkspace.IsField(line, nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters)) ? "  leftTrackCycleMeters: 9" : line).ToArray();
                rewritten = !changed.SequenceEqual(lines);
                File.WriteAllLines(path, changed);
            };

            AssertRolledBack("再生成", "leftTrackCycleMeters");
            Assert.That(rewritten, Is.True, "保存した設定を書き換えられなかった（判定にならない）");
        }

        [Test]
        public void 履帯の対象とクリップが空の版8設定は手順1で対象を選べば既定の周期のまま左右を作って適用でき通常の車両生成で左右の状態に1本ずつ結線される()
        {
            Object.DestroyImmediate(_recipe);
            _settings.leftTrackTarget = null;
            _settings.rightTrackTarget = null;
            _settings.leftTrackClip = null;
            _settings.rightTrackClip = null;
            _settings.leftTrackCycleMeters = 1f;
            _settings.rightTrackCycleMeters = 1f;
            Assert.That((_settings.leftTrackCycleMeters, _settings.rightTrackCycleMeters), Is.EqualTo((1f, 1f)), "既定の周期");

            // 手順1：左右の履帯の対象を、Writer で選ぶ。
            var pick = new SettingsRequest();
            pick.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget)] = TestWorkspace.LeftTrackPath;
            pick.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget)] = TestWorkspace.RightTrackPath;
            SettingsWriteResult picked = YakimaTankSettingsWriter.Write(SettingsPath, pick);
            Assert.That(picked.Succeeded, Is.True, string.Join("\n", picked.Errors));
            _recipe = YakimaTankTrackClipRecipe.CreateFor(_settings);
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);
            Use(Sides.Right, ShapeD, ShapeC, ShapeB, ShapeA);
            YakimaTankTrackClipApplyRequest request = YakimaTankTrackClipApplyRequest.For(_settings);
            request.Generate = Sides.Both;

            AssertSucceeded(Apply(request));
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(_settings.schemaVersion, Is.EqualTo(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion));
            Assert.That((_settings.leftTrackCycleMeters, _settings.rightTrackCycleMeters), Is.EqualTo((1f, 1f)));

            SetupResult generated = YakimaTankSetupService.Generate(_settings);

            Assert.That(generated.Succeeded, Is.True, generated.Error);
            Assert.That(generated.Diagnostics.Where(d => d.Severity == SetupSeverity.Warning &&
                                                         (d.Field == nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) || d.Field == nameof(YakimaTankSetupSettingsV0_8.rightTrackClip))),
                Is.Empty, "履帯のクリップを使えないという知らせ");
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath));
            AnimatorState[] states = controller.layers.Select(layer => layer.stateMachine.states.Single().state).ToArray();
            Assert.That(states[YakimaTankTrackDisplay.LeftLayer].motion, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(LeftPath)), "左の状態のクリップ");
            Assert.That(states[YakimaTankTrackDisplay.RightLayer].motion, Is.SameAs(AssetDatabase.LoadAssetAtPath<AnimationClip>(RightPath)), "右の状態のクリップ");
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath).GetComponent<Animator>().enabled, Is.True, "表示用の Animator");
        }

        /// <summary>初回なら何もない状態、再生成なら左右を一度適用した後で、左右のシェイプを変える。</summary>
        private void PrepareFailure(string when)
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);
            Use(Sides.Right, ShapeA, ShapeB, ShapeC, ShapeD);
            if (when == "再生成")
            {
                AssertSucceeded(Apply(Request(Sides.Both, 1.5f, 2.5f)));
            }

            Use(Sides.Left, ShapeB, ShapeA);
            Use(Sides.Right, ShapeD, ShapeC);
        }

        /// <summary>
        /// 適用して（既定は左右を作る）失敗し、ファイル（設定・クリップ・レシピと .meta、フォルダ）とメモリの設定とレシピが適用の前と同じに戻ったことを確かめる。
        /// 初回なら、今回作ったフォルダも残らず、渡した新しいレシピは保存されない。
        /// </summary>
        private void AssertRolledBack(string when, string error, YakimaTankTrackClipApplyRequest request = null)
        {
            string[] before = Snapshot();
            string settingsBefore = EditorJsonUtility.ToJson(_settings);
            string recipeBefore = EditorJsonUtility.ToJson(_recipe);

            YakimaTankTrackClipSaveResult result = Apply(request ?? Request(Sides.Both, 1.25f, 2.25f));

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
            Assert.That(result.Error, Does.Contain(error));
            Assert.That(result.Error, Does.Not.Contain("元に戻せなかった"));
            Assert.That(result.Outputs, Is.Empty);
            Assert.That(result.Recipe, Is.Null);
            Assert.That(Snapshot(), Is.EqualTo(before), "ファイルかフォルダが適用の前と違う");
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(settingsBefore), "メモリの設定（参照と周期）が適用の前と違う");
            Assert.That(EditorJsonUtility.ToJson(_recipe), Is.EqualTo(recipeBefore), "メモリのレシピ（所有の記録を含む）が適用の前と違う");
            if (when == "初回")
            {
                Assert.That(AssetDatabase.IsValidFolder(Root), Is.False, "今回作ったフォルダが残った");
                Assert.That(EditorUtility.IsPersistent(_recipe), Is.False, "渡した新しいレシピを保存した");
            }
        }

        private static void AssertNotWritten(YakimaTankTrackClipSaveResult result)
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Outputs, Is.Empty);
            Assert.That(result.Recipe, Is.Null);
        }

        private static void AssertSucceeded(YakimaTankTrackClipSaveResult result, bool withRecipe = true)
        {
            Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Succeeded, Is.True);
            if (withRecipe)
            {
                Assert.That(result.Recipe, Is.Not.Null);
                Assert.That(EditorUtility.IsPersistent(result.Recipe), Is.True);
            }
        }

        private static YakimaTankTrackClipApplyRequest Request(Sides generate, float left, float right, Sides clear = Sides.None)
        {
            return new YakimaTankTrackClipApplyRequest { Generate = generate, Clear = clear, LeftCycleMeters = left, RightCycleMeters = right };
        }

        private void Use(Sides side, params string[] shapes)
        {
            _recipe.Side(side).UseShapes(shapes);
            YakimaTankTrackClipGenerator.Confirm(_settings, _recipe, side);
        }

        /// <summary>適用して、成功したら以後は保存したレシピを使う（新しいレシピは保存されず、写しが保存されるため）。</summary>
        private YakimaTankTrackClipSaveResult Apply(YakimaTankTrackClipApplyRequest request)
        {
            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Apply(_settings, _recipe, request, Root);
            if (result.Succeeded && result.Recipe != null && result.Recipe != _recipe)
            {
                if (!EditorUtility.IsPersistent(_recipe))
                {
                    Object.DestroyImmediate(_recipe);
                }

                _recipe = result.Recipe;
            }

            return result;
        }

        /// <summary>一時のフォルダの下の、すべてのファイルのハッシュとフォルダの一覧。</summary>
        private string[] Snapshot()
        {
            return Directory.GetFileSystemEntries(_workspace.Folder, "*", SearchOption.AllDirectories)
                .Select(entry => entry.Replace('\\', '/'))
                .Select(entry => Directory.Exists(entry) ? entry + "/" : entry + " " + TestWorkspace.Hash(entry))
                .OrderBy(line => line, StringComparer.Ordinal)
                .ToArray();
        }

        private static (AnimationClip, AnimationClip, float, float) TrackValues(YakimaTankSetupSettingsV0_8 settings)
        {
            return (settings.leftTrackClip, settings.rightTrackClip, settings.leftTrackCycleMeters, settings.rightTrackCycleMeters);
        }

        /// <summary>左右のクリップと周期だけを values に置き換えた、設定の JSON（ほかの項目を比べるため。設定はそのまま戻す）。</summary>
        private static string JsonWithTrackValues(YakimaTankSetupSettingsV0_8 settings, (AnimationClip, AnimationClip, float, float) values)
        {
            (AnimationClip, AnimationClip, float, float) kept = TrackValues(settings);
            (settings.leftTrackClip, settings.rightTrackClip, settings.leftTrackCycleMeters, settings.rightTrackCycleMeters) = values;
            try
            {
                return EditorJsonUtility.ToJson(settings);
            }
            finally
            {
                (settings.leftTrackClip, settings.rightTrackClip, settings.leftTrackCycleMeters, settings.rightTrackCycleMeters) = kept;
            }
        }

        private static (string guid, long localId) Ids(Object asset)
        {
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId), Is.True);
            return (guid, localId);
        }
    }
}
