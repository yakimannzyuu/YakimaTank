using System;
using System.Collections.Generic;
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
    /// #17 E3：解いた結果から、左右の 1 周期のクリップをメモリの中に組み立てることと、保存の前の書き込み先の突き合わせ。
    /// E2 と同じ合成のモデル（TestWorkspace の戦車の左右の履帯に、4 つのシェイプを持つメッシュ）で試す。
    /// 重みは、元のモデルを生成車両の形（ルートの子 Model）で一時のシーンに置き、SampleAnimation で評価した Renderer の値で読む。
    /// </summary>
    public class YakimaTankTrackClipCurveTests
    {
        private const string ShapeA = "Track A";
        private const string ShapeB = "Track.B";
        private const string ShapeC = "C";
        private const string ShapeD = "D";
        private const float Tolerance = 0.01f;
        private const string LeftBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.LeftTrackPath;
        private const string RightBindingPath = YakimaTankSetupService.ModelName + "/" + TestWorkspace.RightTrackPath;
        private static readonly string[] AllShapes = { ShapeA, ShapeB, ShapeC, ShapeD };

        private readonly List<YakimaTankTrackClipBuild> _builds = new List<YakimaTankTrackClipBuild>();
        private TestWorkspace _workspace;
        private GameObject _model;
        private YakimaTankSetupSettingsV0_8 _settings;
        private YakimaTankTrackClipRecipe _recipe;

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
            YakimaTankTrackClipGenerator.AfterClipForTests = null;
            foreach (YakimaTankTrackClipBuild build in _builds)
            {
                build.Dispose();
            }

            _builds.Clear();
            if (_recipe != null && !EditorUtility.IsPersistent(_recipe))
            {
                Object.DestroyImmediate(_recipe);
            }

            _workspace.Dispose();
        }

        [Test]
        public void ポーズが4つならSPECの5つの時刻にABCDAのキーを置き各区間の中点では隣り合う2つが50ずつになる()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);

            AnimationClip clip = BuildClip(Sides.Left);

            float[] a = W(100f, 0f, 0f, 0f);
            float[] b = W(0f, 100f, 0f, 0f);
            float[] c = W(0f, 0f, 100f, 0f);
            float[] d = W(0f, 0f, 0f, 100f);
            AssertKeys(clip, LeftBindingPath, AllShapes, new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }, new[] { a, b, c, d, a });
            AssertSampled(clip, _settings.leftTrackTarget, AllShapes,
                new[] { 0f, 0.125f, 0.25f, 0.375f, 0.5f, 0.625f, 0.75f, 0.875f, 1f },
                new[] { a, Lerp(a, b, 0.5f), b, Lerp(b, c, 0.5f), c, Lerp(c, d, 0.5f), d, Lerp(d, a, 0.5f), a });
            Assert.That(Lerp(d, a, 0.5f), Is.EqualTo(W(50f, 0f, 0f, 50f)), "SPEC §1.3 の例：0.875 秒では D と A が 50 ずつ");
        }

        [Test]
        public void ポーズが7つならi_7秒に置き1秒の終端に先頭と同じ重みを置いて時刻をフレームに丸めず区間ごとに線形でつなぐ()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC, ShapeD);
            float[][] poses =
            {
                W(100f, 0f, 0f, 0f),
                W(0f, 100f, 0f, 0f),
                W(0f, 0f, 0f, 0f),
                W(0f, 0f, 100f, 0f),
                W(30f, 0f, 60f, 90f),
                W(0f, 0f, 0f, 100f),
                W(50f, 50f, 0f, 0f)
            };
            _recipe.left.poses = poses.Select(Pose).ToList();

            AnimationClip clip = BuildClip(Sides.Left);

            float[] times = Enumerable.Range(0, 7).Select(i => i / 7f).Append(1f).ToArray();
            AssertKeys(clip, LeftBindingPath, AllShapes, times, poses.Append(poses[0]).ToArray());
            Assert.That(times[1] * clip.frameRate % 1f, Is.Not.Zero, "1/7 秒がフレームの境目にある（丸めの判定にならない）");

            // 各キーの時刻と、各区間の 1/4 と中点。基準姿勢（全部 0）と複数の重みのポーズの間も線形。
            var sampled = new List<float>();
            var expected = new List<float[]>();
            for (int i = 0; i < poses.Length; i++)
            {
                foreach (float fraction in new[] { 0f, 0.25f, 0.5f })
                {
                    sampled.Add((i + fraction) / 7f);
                    expected.Add(Lerp(poses[i], poses[(i + 1) % poses.Length], fraction));
                }
            }

            sampled.Add(1f);
            expected.Add(poses[0]);
            AssertSampled(clip, _settings.leftTrackTarget, AllShapes, sampled.ToArray(), expected.ToArray());
        }

        [Test]
        public void 一つのシェイプの0から100で1ピッチ進む型は0秒に0と1秒に100の2つのキーだけで中点が50になり戻しのキーがない()
        {
            Use(Sides.Left, ShapeA);
            _recipe.left.poses[0] = Pose(0f);
            _recipe.left.useEndPose = true;
            _recipe.left.endPose = Pose(100f);

            AnimationClip clip = BuildClip(Sides.Left);

            AssertKeys(clip, LeftBindingPath, new[] { ShapeA }, new[] { 0f, 1f }, new[] { W(0f), W(100f) });
            Assert.That(Curve(clip, LeftBindingPath, ShapeA).keys.Select(key => key.value), Is.Ordered, "100 から 0 へ戻すキーが入った");
            AssertSampled(clip, _settings.leftTrackTarget, new[] { ShapeA }, new[] { 0f, 0.5f, 0.75f, 0.99f }, new[] { W(0f), W(50f), W(75f), W(99f) });
        }

        [Test]
        public void 片側だけ作るとその側のクリップだけを組み立て反対側に割り当て済みのクリップと設定を変えない()
        {
            AnimationClip handRight = CreateClip("Hand_R", RightBindingPath, ShapeA);
            _settings.rightTrackClip = handRight;
            TestWorkspace.Save(_settings);
            string[] handBindings = Written(handRight);
            Use(Sides.Left, ShapeA, ShapeB);

            YakimaTankTrackClipBuild build = Build(Sides.Left);

            AssertSucceeded(build);
            Assert.That(build.Plans.Select(plan => plan.Side), Is.EqualTo(new[] { Sides.Left }));
            Assert.That(build.Clips, Has.Count.EqualTo(1));
            Assert.That(build.Clip(Sides.Right), Is.Null);
            Assert.That(build.Clip(Sides.Left).name, Is.EqualTo("Track_L"));
            Assert.That(Written(build.Clip(Sides.Left)), Is.EquivalentTo(new[] { Key(LeftBindingPath, ShapeA), Key(LeftBindingPath, ShapeB) }));
            Assert.That(_settings.rightTrackClip, Is.SameAs(handRight));
            Assert.That(_settings.leftTrackClip, Is.Null);
            Assert.That(Written(handRight), Is.EqualTo(handBindings));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False, "設定に書き込んだ");
        }

        [Test]
        public void 左右が同じRendererでも別のシェイプなら左右のクリップはそれぞれのシェイプだけを書き互いの重みを変えない()
        {
            _settings.rightTrackTarget = _settings.leftTrackTarget;
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);

            YakimaTankTrackClipBuild build = Build(Sides.Both);

            AssertSucceeded(build);
            AnimationClip left = build.Clip(Sides.Left);
            AnimationClip right = build.Clip(Sides.Right);
            Assert.That(Written(left), Is.EquivalentTo(new[] { Key(LeftBindingPath, ShapeA), Key(LeftBindingPath, ShapeB) }));
            Assert.That(Written(right), Is.EquivalentTo(new[] { Key(LeftBindingPath, ShapeC), Key(LeftBindingPath, ShapeD) }));
            Assert.That(right.name, Is.EqualTo("Track_R"));

            // ポーズ 2 つは 0・0.5 秒、終端は 1 秒。同じ置き場所で、左を 0.25 秒・右を 0.75 秒の順に評価する。
            List<Dictionary<(Object renderer, string shape), float>> weights = Sample((left, 0.25f), (right, 0.75f));
            AssertWeights(weights[0], _settings.leftTrackTarget, AllShapes, W(50f, 50f, 0f, 0f), "左を 0.25 秒");
            AssertWeights(weights[1], _settings.leftTrackTarget, AllShapes, W(50f, 50f, 50f, 50f), "続けて右を 0.75 秒（左の重みは残る）");
        }

        [Test]
        public void 予約文字のある対象とシェイプの名前でもパスとプロパティは名前のままで対象のRendererのシェイプに結び付く()
        {
            const string target = "Belt[0] \\ L.1";
            string[] shapes = { "Link[1]", "Link\\2", "Link/3", "Link.4 x" };
            Mesh mesh = CreateMesh("ReservedMesh", shapes);
            _model = EditModel(_model, contents => AddNode(contents, contents.transform, target).AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh);
            _settings.leftTrackTarget = Renderer(_model, target);
            Use(Sides.Left, shapes);

            YakimaTankTrackClipBuild build = Build(Sides.Left);

            AssertSucceeded(build);
            string path = YakimaTankSetupService.ModelName + "/" + target;
            Assert.That(build.Plans[0].BindingPath, Is.EqualTo(path), "設定のパスの形（\\ を付けた形）を使った");
            Assert.That(_recipe.left.targetPath, Is.EqualTo("Belt\\[0\\] \\\\ L.1"), "設定のパスは、名前の中の \\ [ ] に \\ を付けて区別する");
            AnimationClip clip = build.Clip(Sides.Left);
            Assert.That(Written(clip), Is.EquivalentTo(shapes.Select(shape => Key(path, shape))));
            AssertSampled(clip, _settings.leftTrackTarget, shapes, new[] { 0.125f, 0.625f }, new[] { W(50f, 50f, 0f, 0f), W(0f, 0f, 50f, 50f) });
        }

        [TestCase("左右が同じRendererの同じシェイプ")]
        [TestCase("反対側に割り当て済みのクリップと同じシェイプ")]
        public void 書き込み先が重なると組み立てずに対象とシェイプを示して止まる(string layout)
        {
            Sides sides;
            if (layout == "左右が同じRendererの同じシェイプ")
            {
                _settings.rightTrackTarget = _settings.leftTrackTarget;
                Use(Sides.Left, ShapeA, ShapeB);
                Use(Sides.Right, ShapeB, ShapeC);
                sides = Sides.Both;
            }
            else
            {
                _settings.rightTrackClip = CreateClip("Hand_R_Shared", LeftBindingPath, ShapeB);
                Use(Sides.Left, ShapeA, ShapeB);
                sides = Sides.Left;
            }

            YakimaTankTrackClipBuild build = Build(sides);

            Assert.That(build.Clips, Is.Empty);
            Assert.That(build.Plans, Is.Empty);
            AssertOnly(build.Diagnostics, Sides.Both, Problem.DuplicateBinding, LeftBindingPath, ShapeB);
        }

        [TestCase("反対側に重なるクリップを割り当てた", Problem.DuplicateBinding, Sides.Both, "Hand_R_Shared", ShapeB)]
        [TestCase("Transformのカーブを足した", Problem.ClipMismatch, Sides.Left, "Transform", "m_LocalPosition.x")]
        [TestCase("反対側のシェイプのカーブを足した", Problem.ClipMismatch, Sides.Left, "余分なカーブ " + RightBindingPath, ShapeC)]
        [TestCase("シェイプのカーブを消した", Problem.ClipMismatch, Sides.Left, "足りないカーブ " + LeftBindingPath, ShapeB)]
        [TestCase("イベントを足した", Problem.ClipMismatch, Sides.Left, "イベント 1 個", "Track_L")]
        [TestCase("対象の名前を変えた", Problem.BindingUnresolved, Sides.Left, LeftBindingPath, "LeftBelt")]
        [TestCase("対象を反対側の履帯に変えた", Problem.BindingUnresolved, Sides.Left, LeftBindingPath, TestWorkspace.RightTrackPath)]
        [TestCase("シェイプがメッシュから消えた", Problem.BindingUnresolved, Sides.Left, LeftBindingPath, ShapeB)]
        public void 保存の前の突き合わせは組み立てた後に変わった書き込み先を側と原因を示して止める(string change, Problem expected, Sides sides, string first, string second)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            YakimaTankTrackClipBuild build = Build(Sides.Left);
            AssertSucceeded(build);
            Assert.That(YakimaTankTrackClipGenerator.CheckClips(_settings, build), Is.Empty, "変える前に誤りがある（判定にならない）");
            AnimationClip clip = build.Clip(Sides.Left);

            switch (change)
            {
                case "反対側に重なるクリップを割り当てた":
                    _settings.rightTrackClip = CreateClip("Hand_R_Shared", LeftBindingPath, ShapeB);
                    break;
                case "Transformのカーブを足した":
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(YakimaTankSetupService.ModelName, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0f, 0f, 1f, 1f));
                    break;
                case "反対側のシェイプのカーブを足した":
                    AnimationUtility.SetEditorCurve(clip, Binding(RightBindingPath, ShapeC), AnimationCurve.Linear(0f, 0f, 1f, 100f));
                    break;
                case "シェイプのカーブを消した":
                    AnimationUtility.SetEditorCurve(clip, Binding(LeftBindingPath, ShapeB), null);
                    break;
                case "イベントを足した":
                    AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { time = 0.5f, functionName = "Fire" } });
                    break;
                case "対象の名前を変えた":
                    _model = EditModel(_model, contents => contents.transform.Find(TestWorkspace.LeftTrackPath).name = "LeftBelt");
                    Assert.That(_settings.leftTrackTarget.name, Is.EqualTo("LeftBelt"), "設定の対象が名前を変えた Renderer を指していない（判定にならない）");
                    break;
                case "対象を反対側の履帯に変えた":
                    _settings.leftTrackTarget = _settings.rightTrackTarget;
                    break;
                case "シェイプがメッシュから消えた":
                    RewriteShapes(_settings.leftTrackTarget.sharedMesh, ShapeA, ShapeC, ShapeD);
                    break;
                default:
                    Assert.Fail("試験の入力の誤り: " + change);
                    break;
            }

            AssertOnly(YakimaTankTrackClipGenerator.CheckClips(_settings, build), sides, expected, first, second);
        }

        [Test]
        public void 同じ入力からは何度組み立てても同じ書き込み先と同じキーと同じ設定のクリップになる()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            _recipe.left.poses = new[] { Pose(100f, 0f, 0f), Pose(0f, 0f, 0f), Pose(0f, 100f, 0f), Pose(20f, 40f, 60f), Pose(0f, 0f, 100f) }.ToList();
            Use(Sides.Right, ShapeD, ShapeA);

            YakimaTankTrackClipBuild first = Build(Sides.Both);
            YakimaTankTrackClipBuild second = Build(Sides.Both);

            AssertSucceeded(first);
            AssertSucceeded(second);
            foreach (Sides side in new[] { Sides.Left, Sides.Right })
            {
                Assert.That(second.Clip(side), Is.Not.SameAs(first.Clip(side)));
                Assert.That(DescribeClip(second.Clip(side)), Is.EqualTo(DescribeClip(first.Clip(side))), side.ToString());
            }
        }

        [Test]
        public void 組み立てたクリップは保存せず採用したシェイプのカーブだけを持ち反対側とTransformと参照のカーブとイベントとルートの動きを含まない()
        {
            Use(Sides.Left, ShapeA, ShapeB, ShapeC);
            Use(Sides.Right, ShapeD, ShapeA);
            string[] assetsBefore = AssetDatabase.FindAssets("t:Object", new[] { _workspace.Folder });

            YakimaTankTrackClipBuild build = Build(Sides.Both);

            AssertSucceeded(build);
            foreach (YakimaTankTrackClipPlan plan in build.Plans)
            {
                AnimationClip clip = build.Clip(plan.Side);
                string what = plan.Side.ToString();
                Assert.That(clip.name, Is.EqualTo(plan.Side == Sides.Left ? "Track_L" : "Track_R"), what);
                Assert.That(EditorUtility.IsPersistent(clip), Is.False, what + "：保存した");
                Assert.That(Written(clip), Is.EquivalentTo(plan.Bindings.Select(Key)), what);
                Assert.That(AnimationUtility.GetCurveBindings(clip).Select(binding => binding.type), Is.All.EqualTo(typeof(SkinnedMeshRenderer)), what);
                Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip), Is.Empty, what);
                Assert.That(AnimationUtility.GetAnimationEvents(clip), Is.Empty, what);
                Assert.That(clip.legacy, Is.False, what);
                Assert.That(clip.length, Is.EqualTo(1f), what);
                Assert.That(AnimationUtility.GetAnimationClipSettings(clip).loopTime, Is.True, what);
                Assert.That(clip.isLooping, Is.True, what);
                Assert.That(clip.hasRootCurves, Is.False, what);
                Assert.That(clip.hasMotionCurves, Is.False, what);
            }

            Assert.That(Written(build.Clip(Sides.Left)).Intersect(Written(build.Clip(Sides.Right))), Is.Empty, "左右が同じ書き込み先を持つ");
            Assert.That(AssetDatabase.FindAssets("t:Object", new[] { _workspace.Folder }), Is.EquivalentTo(assetsBefore), "アセットを作った");
            Assert.That(AssetDatabase.IsValidFolder(YakimaTankTrackClipRecipe.FolderFor(_settings)), Is.False, "正規の出力先を作った");
            Assert.That(_settings.leftTrackClip, Is.Null);
            Assert.That(_settings.rightTrackClip, Is.Null);
            Assert.That(EditorUtility.IsDirty(_settings), Is.False, "設定に書き込んだ");
            Assert.That(EditorUtility.IsPersistent(_recipe), Is.False, "レシピを保存した");
        }

        [Test]
        public void 組み立ての結果を捨てると保存していないクリップだけを消し保存したクリップは残す()
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            YakimaTankTrackClipBuild build = Build(Sides.Both);
            AssertSucceeded(build);
            AnimationClip left = build.Clip(Sides.Left);
            AnimationClip right = build.Clip(Sides.Right);
            AssetDatabase.CreateAsset(left, _workspace.Folder + "/Track_L.anim");

            build.Dispose();

            Assert.That(left == null, Is.False, "保存したクリップを消した");
            Assert.That(right == null, Is.True, "保存していないクリップが残った");
            Assert.That(build.Clips, Is.Empty);
            Assert.That(build.Plans, Is.Empty);
        }

        [TestCase(Sides.Left)]
        [TestCase(Sides.Right)]
        public void 組み立ての途中で例外が出るとそれまでに作ったクリップを捨ててから同じ例外を投げる(Sides failAt)
        {
            Use(Sides.Left, ShapeA, ShapeB);
            Use(Sides.Right, ShapeC, ShapeD);
            var made = new List<AnimationClip>();
            var names = new List<string>();
            YakimaTankTrackClipGenerator.AfterClipForTests = clip =>
            {
                made.Add(clip);
                names.Add(clip.name);
                if (clip.name == YakimaTankTrackClipGenerator.ClipName(failAt))
                {
                    throw new InvalidOperationException("試験で組み立てを失敗させた");
                }
            };

            var thrown = Assert.Throws<InvalidOperationException>(() => YakimaTankTrackClipGenerator.Build(_settings, _recipe, Sides.Both));

            Assert.That(thrown.Message, Is.EqualTo("試験で組み立てを失敗させた"));
            Assert.That(names, Is.EqualTo(failAt == Sides.Left ? new[] { "Track_L" } : new[] { "Track_L", "Track_R" }), "失敗させた所までに作ったクリップが違う（判定にならない）");
            Assert.That(made.Select(clip => clip == null), Is.All.True, "組み立てたクリップがメモリに残った");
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
            return build;
        }

        private AnimationClip BuildClip(Sides side)
        {
            YakimaTankTrackClipBuild build = Build(side);
            AssertSucceeded(build);
            return build.Clip(side);
        }

        private static void AssertSucceeded(YakimaTankTrackClipBuild build)
        {
            Assert.That(build.Diagnostics, Is.Empty, string.Join("\n", build.Diagnostics));
            Assert.That(build.Clips, Is.Not.Empty);
            Assert.That(build.Clips, Has.Count.EqualTo(build.Plans.Count));
        }

        /// <summary>診断がちょうど 1 つで、側・原因と、側の名前と mentioned を含む文になっている。</summary>
        private static void AssertOnly(List<YakimaTankTrackClipDiagnostic> diagnostics, Sides sides, Problem problem, params string[] mentioned)
        {
            Assert.That(diagnostics, Has.Count.EqualTo(1), string.Join("\n", diagnostics));
            YakimaTankTrackClipDiagnostic diagnostic = diagnostics[0];
            Assert.That(diagnostic.Sides, Is.EqualTo(sides), diagnostic.ToString());
            Assert.That(diagnostic.Problem, Is.EqualTo(problem), diagnostic.ToString());
            Assert.That(diagnostic.Message, Does.Contain(YakimaTankTrackClipGenerator.Label(sides)));
            foreach (string text in mentioned)
            {
                Assert.That(diagnostic.Message, Does.Contain(text));
            }
        }

        /// <summary>シェイプごとのカーブが、times の時刻に rows の重みのキーだけを持ち（時刻は完全に一致）、どのキーも左右の接線が線形。</summary>
        private static void AssertKeys(AnimationClip clip, string path, string[] shapes, float[] times, float[][] rows)
        {
            Assert.That(Written(clip), Is.EquivalentTo(shapes.Select(shape => Key(path, shape))));
            Assert.That(clip.length, Is.EqualTo(1f));
            for (int column = 0; column < shapes.Length; column++)
            {
                string shape = shapes[column];
                AnimationCurve curve = Curve(clip, path, shape);
                Assert.That(curve.keys.Select(key => key.time), Is.EqualTo(times), $"「{shape}」のキーの時刻");
                Assert.That(curve.keys.Select(key => key.value), Is.EqualTo(rows.Select(row => row[column])), $"「{shape}」のキーの重み");
                for (int i = 0; i < curve.length; i++)
                {
                    Assert.That(AnimationUtility.GetKeyLeftTangentMode(curve, i), Is.EqualTo(AnimationUtility.TangentMode.Linear), $"「{shape}」のキー {i} の左の接線");
                    Assert.That(AnimationUtility.GetKeyRightTangentMode(curve, i), Is.EqualTo(AnimationUtility.TangentMode.Linear), $"「{shape}」のキー {i} の右の接線");
                }
            }
        }

        /// <summary>時刻ごとに、対象の Renderer の shapes の重みが rows のとおりで、ほかのシェイプと Renderer は 0 のまま。</summary>
        private void AssertSampled(AnimationClip clip, SkinnedMeshRenderer target, string[] shapes, float[] times, float[][] rows)
        {
            List<Dictionary<(Object renderer, string shape), float>> weights = Sample(times.Select(time => (clip, time)).ToArray());
            for (int i = 0; i < times.Length; i++)
            {
                AssertWeights(weights[i], target, shapes, rows[i], $"{times[i]:F4} 秒");
            }
        }

        private static void AssertWeights(Dictionary<(Object renderer, string shape), float> weights, SkinnedMeshRenderer target, string[] shapes, float[] expected, string at)
        {
            foreach (string shape in shapes)
            {
                Assert.That(weights.ContainsKey((target, shape)), Is.True, $"{at}：対象の「{shape}」を評価で読めない");
            }

            foreach (KeyValuePair<(Object renderer, string shape), float> weight in weights)
            {
                int column = weight.Key.renderer == target ? Array.IndexOf(shapes, weight.Key.shape) : -1;
                float want = column < 0 ? 0f : expected[column];
                Assert.That(weight.Value, Is.EqualTo(want).Within(Tolerance), $"{at} の {weight.Key.renderer.name} の「{weight.Key.shape}」");
            }
        }

        /// <summary>
        /// 元のモデルを生成車両の形（ルートの子 Model）で一時のシーンに置き、クリップと時刻の順に評価して、その都度のすべての SkinnedMeshRenderer のシェイプの重みを返す。
        /// キーは（元のモデルの中の Renderer、シェイプの名前）。同じ置き場所で続けて評価するので、前の評価で動いた重みは、次のクリップが書かなければ残る。
        /// </summary>
        private List<Dictionary<(Object renderer, string shape), float>> Sample(params (AnimationClip clip, float time)[] steps)
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = YakimaTankSetupService.CreateInScene(preview, "Vehicle");
                var model = (GameObject)PrefabUtility.InstantiatePrefab(_settings.modelPrefab, root.transform);
                model.name = YakimaTankSetupService.ModelName;
                SkinnedMeshRenderer[] renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(renderer => renderer.sharedMesh != null).ToArray();
                var results = new List<Dictionary<(Object renderer, string shape), float>>();
                foreach ((AnimationClip clip, float time) in steps)
                {
                    clip.SampleAnimation(root, time);
                    var weights = new Dictionary<(Object renderer, string shape), float>();
                    foreach (SkinnedMeshRenderer renderer in renderers)
                    {
                        Object source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
                        for (int i = 0; i < renderer.sharedMesh.blendShapeCount; i++)
                        {
                            weights[(source, renderer.sharedMesh.GetBlendShapeName(i))] = renderer.GetBlendShapeWeight(i);
                        }
                    }

                    results.Add(weights);
                }

                return results;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static string DescribeClip(AnimationClip clip)
        {
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            IEnumerable<string> curves = AnimationUtility.GetCurveBindings(clip).Select(binding =>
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

        private static float[] W(params float[] weights)
        {
            return weights;
        }

        private static float[] Lerp(float[] from, float[] to, float t)
        {
            return from.Select((value, i) => value + (to[i] - value) * t).ToArray();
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

        /// <summary>クリップのすべての書き込み先（float と参照のカーブ）。</summary>
        private static string[] Written(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)).Select(Key).ToArray();
        }

        private static AnimationCurve Curve(AnimationClip clip, string path, string shape)
        {
            return AnimationUtility.GetEditorCurve(clip, Binding(path, shape));
        }

        private AnimationClip CreateClip(string name, string path, string shape)
        {
            var clip = new AnimationClip { name = name };
            AnimationUtility.SetEditorCurve(clip, Binding(path, shape), AnimationCurve.Linear(0f, 0f, 1f, 100f));
            AssetDatabase.CreateAsset(clip, _workspace.Folder + "/" + name + ".anim");
            return clip;
        }

        private static SkinnedMeshRenderer Renderer(GameObject model, string path)
        {
            return model.transform.Find(path).GetComponent<SkinnedMeshRenderer>();
        }

        /// <summary>TestWorkspace の演出の部位のある戦車の、左右の履帯（メッシュなし）に、4 つのシェイプを持つ別々のメッシュを付ける（E2 と同じ）。</summary>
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
            GameObject node = YakimaTankSetupService.CreateInScene(contents.scene, name);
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

        /// <summary>同じメッシュのアセット（GUID と local file ID はそのまま）のシェイプを書き直し、ファイルから読み直す（E2 と同じ）。</summary>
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
