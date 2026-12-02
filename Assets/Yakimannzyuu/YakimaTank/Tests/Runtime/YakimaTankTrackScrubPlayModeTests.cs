using System.Collections;
using System.IO;
using NUnit.Framework;
using Tsvrc.UdonTestKit;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;
using Yakimannzyuu.YakimaTank.Tests.Udon;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// #14 T1：Udon から、表示用 Animator の左右のレイヤーを Animator.Play(int, int, float) でスクラブできるか。
    /// Udon の変数の値は Animator が実際に評価したことの証拠にならないので、位相は Renderer の blendShape の重みで読む。
    /// クリップは #17 の生成器を使わずにここで組み、後続（T7）が作るのと同じバインドにする。
    /// </summary>
    public class YakimaTankTrackScrubPlayModeTests : ClientSimTestBase, IPrebuildSetup, IPostBuildCleanup
    {
        private const string WorkspaceName = "TrackScrub";
        private const string LeftShape = "LeftTrack";
        private const string RightShape = "RightTrack";
        private const string OriginalShape = "Original";

        // 位相 0 でも重みを 0 にしない。0 だと、Animator が何も評価していなくても既定の状態と見分けられない。
        private const float BaseWeight = 10f;
        private const float SpanWeight = 80f;
        private const float OriginalWeight = 40f;
        private const float Tolerance = 0.5f;
        private const int FrameLimit = 10;
        private const int SettleFrames = 3;

        private const int Left = 0;
        private const int Right = 1;
        private const int Original = 2;
        private static readonly string[] Shapes = { LeftShape, RightShape, OriginalShape };

        private static readonly int LeftState = Animator.StringToHash("Left.Track");
        private static readonly int RightState = Animator.StringToHash("Right.Track");

        private GameObject _vehicle;
        private UdonBehaviour _probe;
        private TrackWeightRecorder _recorder;
        private float _left;
        private float _right;
        private bool _leftAnimated;
        private bool _rightAnimated;
        private bool _checkOriginal;

        public YakimaTankTrackScrubPlayModeTests() : base(TestScene.Empty("YakimaTankTrackScrubTest"))
        {
        }

        private static string Folder => new TestWorkspace(WorkspaceName).Folder;

        /// <summary>Play の中で U# の Prefab を作ると Udon に値が入らないので、Play の前に作る。</summary>
        public void Setup()
        {
            string folder = Folder;
            Mesh mesh = CreateMesh(folder + "/Track.asset");

            // 右は左の 2 倍の長さにする。位相が秒ではなく正規化した時間として効くことも同時に見るため。
            AnimationClip left = Ramp(folder + "/Left.anim", "Model/Hull", LeftShape, 1f);
            AnimationClip right = Ramp(folder + "/Right.anim", "Model/Hull", RightShape, 2f);
            AnimationClip leftOnModel = Ramp(folder + "/LeftOnModel.anim", "Model", LeftShape, 1f);
            AnimationClip rightOnModel = Ramp(folder + "/RightOnModel.anim", "Model", RightShape, 2f);

            AnimatorController both = Display(folder + "/Both.controller", left, right);
            AnimatorController original = OriginalController(folder + "/Original.controller", folder + "/Original.anim");
            SaveVehicle(folder + "/Both.prefab", mesh, both, null, false);
            SaveVehicle(folder + "/MissingRight.prefab", mesh, Display(folder + "/MissingRight.controller", left, null), null, false);
            SaveVehicle(folder + "/MissingLeft.prefab", mesh, Display(folder + "/MissingLeft.controller", null, right), null, false);
            SaveVehicle(folder + "/WithOriginal.prefab", mesh, both, original, false);
            SaveVehicle(folder + "/OnModel.prefab", mesh, Display(folder + "/OnModel.controller", leftOnModel, rightOnModel), null, true);
            AssetDatabase.SaveAssets();
        }

        public void Cleanup()
        {
            new TestWorkspace(WorkspaceName).Dispose();
            TestWorkspace.DeleteRootIfEmpty();
        }

        [UnityTest]
        public IEnumerator 同じフレームで左右を別々の位相にできる()
        {
            yield return Spawn("Both");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Scrub("(0.60, 0.10)", 0.60f, 0.10f);
        }

        [UnityTest]
        public IEnumerator 片側の位相を保ったまま他側だけ変えられる()
        {
            yield return Spawn("Both");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Scrub("左を保ったまま右だけ 0.50", null, 0.50f);
            yield return Scrub("右を保ったまま左だけ 0.60", 0.60f, null);
        }

        [UnityTest]
        public IEnumerator Playを呼ばなくても同じ位相を毎フレーム入れても位相を保つ()
        {
            yield return Spawn("Both");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Hold("Play を呼ばずに保持", false);
            yield return Hold("同じ位相を毎フレーム入れて保持", true);
        }

        [UnityTest]
        public IEnumerator 位相を逆に送れて0をまたいでも位相どおりになる()
        {
            yield return Spawn("Both");
            yield return Scrub("(0.25, 0.50)", 0.25f, 0.50f);
            yield return Scrub("右を逆に送る 0.50→0.40", null, 0.40f);
            yield return Scrub("右を逆に送る 0.40→0.10", null, 0.10f);
            yield return Scrub("右を逆に送って 0 をまたぐ 0.10→0.90", null, 0.90f);
            yield return Scrub("左右とも逆に送る (0.05, 0.70)", 0.05f, 0.70f);
        }

        [UnityTest]
        public IEnumerator 片側の素材がなくても他側が動く([Values(false, true)] bool missingLeft)
        {
            yield return Spawn(missingLeft ? "MissingLeft" : "MissingRight", leftAnimated: !missingLeft, rightAnimated: missingLeft);
            yield return Scrub("素材のない側にも Play (0.30, 0.60)", 0.30f, 0.60f);
            if (missingLeft)
            {
                yield return Scrub("右だけ Play 0.80", null, 0.80f);
                yield return Scrub("右だけ逆に送る 0.80→0.20", null, 0.20f);
            }
            else
            {
                yield return Scrub("左だけ Play 0.80", 0.80f, null);
                yield return Scrub("左だけ逆に送る 0.80→0.20", 0.20f, null);
            }

            yield return Hold("Play を呼ばずに保持", false);
        }

        [UnityTest]
        public IEnumerator 元のモデルのAnimatorと一緒に動く()
        {
            yield return Spawn("WithOriginal", checkOriginal: true);
            Animator own = _vehicle.transform.Find("Model").GetComponent<Animator>();
            Assert.That(own.runtimeAnimatorController.name, Is.EqualTo("Original"), "元のモデルの Controller が置き換わった");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Scrub("左を保ったまま右だけ 0.50", null, 0.50f);
            yield return Hold("Play を呼ばずに保持", false);
            yield return Scrub("右を逆に送る 0.50→0.10", null, 0.10f);
            yield return Scrub("右を逆に送って 0 をまたぐ 0.10→0.90", null, 0.90f);
        }

        [UnityTest]
        public IEnumerator Model自身のRendererでも動く()
        {
            yield return Spawn("OnModel");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Scrub("左を保ったまま右だけ 0.50", null, 0.50f);
        }

        private IEnumerator Spawn(string name, bool leftAnimated = true, bool rightAnimated = true, bool checkOriginal = false)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/" + name + ".prefab");
            Assert.That(prefab, Is.Not.Null, "試験の車両がない: " + name);
            _vehicle = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity);
            _probe = _vehicle.transform.Find("Effects").GetComponent<UdonBehaviour>();
            Assert.That(UdonSharpEditorUtility.GetUdonSharpBehaviourType(_probe), Is.EqualTo(typeof(YakimaTankTrackScrubProbe)), "試験の Udon がない");

            // 状態が見つからない Play は警告を出すだけで止まらないので、先に引けることを確かめる。
            Animator display = _vehicle.GetComponent<Animator>();
            Assert.That(display.HasState(0, LeftState), Is.True, "左のレイヤーに Left.Track の状態がない");
            Assert.That(display.HasState(1, RightState), Is.True, "右のレイヤーに Right.Track の状態がない");
            _recorder = _vehicle.AddComponent<TrackWeightRecorder>();
            _recorder.Watch(_vehicle.GetComponentInChildren<SkinnedMeshRenderer>(), Shapes);
            _left = 0f;
            _right = 0f;
            _leftAnimated = leftAnimated;
            _rightAnimated = rightAnimated;
            _checkOriginal = checkOriginal;

            float deadline = Time.realtimeSinceStartup + 20f;
            while (!Flag(nameof(YakimaTankTrackScrubProbe.ready)) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Flag(nameof(YakimaTankTrackScrubProbe.ready)), Is.True, "試験の Udon が動き出さない");
            yield return WaitFrames(SettleFrames);
            Assert.That(_recorder.Weights, Is.Not.Empty, "LateUpdate の記録がない");
            float[] last = _recorder.Weights[_recorder.Weights.Count - 1];
            Assert.That(Ok(last, Left) && Ok(last, Right) && (!_checkOriginal || Ok(last, Original)), Is.True,
                "Play の前に、既定の状態（位相 0）が評価されていない。" + Describe(last));
        }

        /// <summary>
        /// 0 は、Udon が Play を呼んだのと同じフレームの評価で位相どおりになったことを表す。
        /// 変えない側と元の Controller の値は、記録したすべてのフレームで崩れてはいけない。
        /// 両側を変えるときは、片側だけが先に変わったフレームがあってはいけない。
        /// </summary>
        private IEnumerator Scrub(string step, float? left, float? right)
        {
            bool leftChanges = left.HasValue && _leftAnimated && !Mathf.Approximately(left.Value, _left);
            bool rightChanges = right.HasValue && _rightAnimated && !Mathf.Approximately(right.Value, _right);
            Assert.That(leftChanges || rightChanges, Is.True, step + "：重みが変わる側がない（試験の書き誤り）");

            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.playLeft), left.HasValue);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.playRight), right.HasValue);
            if (left.HasValue)
            {
                _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.leftPhase), left.Value);
                _left = left.Value;
            }

            if (right.HasValue)
            {
                _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.rightPhase), right.Value);
                _right = right.Value;
            }

            _recorder.Clear();
            int before = PlayCount;
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.requested), true);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (PlayCount == before && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(PlayCount, Is.GreaterThan(before), step + "：Udon の Update が Play まで進まない");

            // コルーチンは Update の後に再開するので、ここで初めて増えたのを見たフレームが、Udon が Play を呼んだフレーム。
            int played = Time.frameCount;
            yield return WaitFrames(FrameLimit + SettleFrames + 1);

            // 記録が飛ぶと、位相どおりになったフレームを実際より遅く数える。
            Assert.That(_recorder.Frames, Does.Contain(played), step + "：Play を呼んだフレームの記録がない");
            for (int i = 1; i < _recorder.Frames.Count; i++)
            {
                Assert.That(_recorder.Frames[i], Is.EqualTo(_recorder.Frames[i - 1] + 1), step + "：LateUpdate の記録のフレームが飛んだ");
            }

            int matched = -1;
            int split = 0;
            for (int i = 0; i < _recorder.Frames.Count; i++)
            {
                int frame = _recorder.Frames[i];
                float[] weights = _recorder.Weights[i];
                string at = $"{step}：フレーム {frame - played}（Play のフレームを 0）で";
                if (!leftChanges)
                {
                    Assert.That(Ok(weights, Left), Is.True, at + "、変えない左が崩れた。" + Describe(weights));
                }

                if (!rightChanges)
                {
                    Assert.That(Ok(weights, Right), Is.True, at + "、変えない右が崩れた。" + Describe(weights));
                }

                if (_checkOriginal)
                {
                    Assert.That(Ok(weights, Original), Is.True, at + "、元の Controller の値が崩れた。" + Describe(weights));
                }

                bool leftOk = Ok(weights, Left);
                bool rightOk = Ok(weights, Right);
                if (matched >= 0)
                {
                    Assert.That(leftOk && rightOk, Is.True, at + "、いったん位相どおりになった後に崩れた。" + Describe(weights));
                }
                else if (leftOk && rightOk)
                {
                    matched = frame;
                }
                else if (leftChanges && rightChanges && leftOk != rightOk)
                {
                    split++;
                }
            }

            float[] lastWeights = _recorder.Weights[_recorder.Weights.Count - 1];
            Assert.That(matched, Is.Not.EqualTo(-1), $"{step}：Play から {FrameLimit} フレーム過ぎても位相どおりにならない。{Describe(lastWeights)}");
            Assert.That(matched, Is.GreaterThanOrEqualTo(played), $"{step}：Play より前のフレームで位相どおりになった（記録の取り違え）");
            Assert.That(matched - played, Is.LessThanOrEqualTo(FrameLimit), $"{step}：位相どおりになるまで {matched - played} フレームかかった");
            Assert.That(split, Is.Zero, $"{step}：左右の片側だけが先に変わったフレームが {split} 回あった");
            Debug.Log($"[T1] {step}：Play を呼んだフレームを 0 として、フレーム {matched - played} の評価で位相どおり（以後 {SettleFrames} フレーム以上保持）。{Describe(lastWeights)}");
        }

        /// <summary>
        /// 5 フレーム以上、かつ 1 秒以上見る。数フレームだけだと、状態速度 0 が効かずに進んでいても、進みが許容に収まって見逃す。
        /// </summary>
        private IEnumerator Hold(string step, bool continuous)
        {
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.playLeft), true);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.playRight), true);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.leftPhase), _left);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.rightPhase), _right);
            _recorder.Clear();
            int before = PlayCount;
            int startFrame = Time.frameCount;
            float startTime = Time.time;
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.continuous), continuous);
            while (Time.frameCount < startFrame + 5 || Time.time - startTime < 1f)
            {
                yield return null;
            }

            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.continuous), false);
            int frames = Time.frameCount - startFrame;
            float seconds = Time.time - startTime;
            int plays = PlayCount - before;
            for (int i = 0; i < _recorder.Weights.Count; i++)
            {
                float[] weights = _recorder.Weights[i];
                Assert.That(Ok(weights, Left) && Ok(weights, Right) && (!_checkOriginal || Ok(weights, Original)), Is.True,
                    $"{step}：{_recorder.Frames[i] - startFrame} フレーム目に位相が動いた。{Describe(weights)}");
            }

            Assert.That(_recorder.Weights.Count, Is.GreaterThanOrEqualTo(5), step + "：LateUpdate の記録が 5 フレームに足りない");
            if (continuous)
            {
                Assert.That(plays, Is.GreaterThan(0), step + "：Udon が Play を呼んでいない（保持の確かめにならない）");
            }

            Debug.Log($"[T1] {step}：{frames} フレーム・{seconds:F2} 秒のあいだ位相どおり（Play {plays} 回）。{Describe(_recorder.Weights[_recorder.Weights.Count - 1])}");
        }

        private static IEnumerator WaitFrames(int count)
        {
            int target = Time.frameCount + count;
            while (Time.frameCount < target)
            {
                yield return null;
            }
        }

        private int PlayCount => (int)_probe.GetProgramVariable(nameof(YakimaTankTrackScrubProbe.playCount));

        private bool Flag(string name)
        {
            return _probe.GetProgramVariable(name) is bool value && value;
        }

        /// <summary>素材のない側は Animator が書かないので、メッシュの初期値 0 のまま。</summary>
        private float Expected(int shape)
        {
            switch (shape)
            {
                case Left:
                    return _leftAnimated ? BaseWeight + SpanWeight * _left : 0f;
                case Right:
                    return _rightAnimated ? BaseWeight + SpanWeight * _right : 0f;
                default:
                    return OriginalWeight;
            }
        }

        private bool Ok(float[] weights, int shape)
        {
            return Mathf.Abs(weights[shape] - Expected(shape)) <= Tolerance;
        }

        private string Describe(float[] weights)
        {
            string text = $"左 {weights[Left]:F2}（期待 {Expected(Left):F2}）、右 {weights[Right]:F2}（期待 {Expected(Right):F2}）";
            return _checkOriginal ? text + $"、元 {weights[Original]:F2}（期待 {OriginalWeight:F2}）" : text;
        }

        private static Mesh CreateMesh(string path)
        {
            var mesh = new Mesh { name = "Track" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2 };
            Vector3[] delta = { Vector3.forward, Vector3.forward, Vector3.forward };
            foreach (string shape in Shapes)
            {
                mesh.AddBlendShapeFrame(shape, 100f, delta, null, null);
            }

            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        /// <summary>ループにするのは、製品の履帯クリップと同じ設定で試すため。</summary>
        private static AnimationClip Ramp(string path, string rendererPath, string shape, float length)
        {
            var clip = new AnimationClip { name = Path.GetFileNameWithoutExtension(path) };
            EditorCurveBinding binding = EditorCurveBinding.FloatCurve(rendererPath, typeof(SkinnedMeshRenderer), "blendShape." + shape);
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Linear(0f, BaseWeight, length, BaseWeight + SpanWeight));
            Loop(clip);
            AssetDatabase.CreateAsset(clip, path);
            return clip;
        }

        private static void Loop(AnimationClip clip)
        {
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
        }

        /// <summary>null の側は、状態はあるが素材がない（モデルにその側の履帯がない場合）。</summary>
        private static AnimatorController Display(string path, AnimationClip left, AnimationClip right)
        {
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AnimatorControllerLayer[] layers = controller.layers;
            layers[0].name = "Left";

            // 完全な状態名はレイヤーの名前ではなく状態機械の名前から作られる。レイヤーだけ改名すると "Base Layer.Track" のままになり、
            // Play が "State could not be found" の警告だけを出して何もしない（T1 の初回の実行で確かめた）。
            layers[0].stateMachine.name = "Left";
            EditorUtility.SetDirty(layers[0].stateMachine);
            controller.layers = layers;
            controller.AddLayer("Right");
            layers = controller.layers;
            layers[1].defaultWeight = 1f;
            controller.layers = layers;
            AddTrackState(controller.layers[0].stateMachine, left);
            AddTrackState(controller.layers[1].stateMachine, right);
            EditorUtility.SetDirty(controller);
            return controller;
        }

        private static void AddTrackState(AnimatorStateMachine machine, AnimationClip clip)
        {
            AnimatorState state = machine.AddState("Track");
            state.motion = clip;
            state.speed = 0f;
            state.writeDefaultValues = false;
            machine.defaultState = state;
            EditorUtility.SetDirty(state);
            EditorUtility.SetDirty(machine);
        }

        /// <summary>モデルの元の Controller の代わり。読み込んだモデルによくある Write Defaults オンのまま、左右とは別のシェイプを動かす。</summary>
        private static AnimatorController OriginalController(string path, string clipPath)
        {
            var clip = new AnimationClip { name = "Original" };
            EditorCurveBinding binding = EditorCurveBinding.FloatCurve("Hull", typeof(SkinnedMeshRenderer), "blendShape." + OriginalShape);
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f, OriginalWeight));
            Loop(clip);
            AssetDatabase.CreateAsset(clip, clipPath);

            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AnimatorStateMachine machine = controller.layers[0].stateMachine;
            AnimatorState state = machine.AddState("Original");
            state.motion = clip;
            machine.defaultState = state;
            EditorUtility.SetDirty(state);
            EditorUtility.SetDirty(machine);
            EditorUtility.SetDirty(controller);
            return controller;
        }

        private static void SaveVehicle(string path, Mesh mesh, RuntimeAnimatorController display, RuntimeAnimatorController original, bool rendererOnModel)
        {
            var root = new GameObject(Path.GetFileNameWithoutExtension(path));
            try
            {
                Animator animator = root.AddComponent<Animator>();
                animator.runtimeAnimatorController = display;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                var model = new GameObject("Model");
                model.transform.SetParent(root.transform, false);
                if (original != null)
                {
                    Animator own = model.AddComponent<Animator>();
                    own.runtimeAnimatorController = original;
                    own.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                }

                GameObject rendererObject = model;
                if (!rendererOnModel)
                {
                    rendererObject = new GameObject("Hull");
                    rendererObject.transform.SetParent(model.transform, false);
                }

                rendererObject.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;

                var effects = new GameObject("Effects");
                effects.transform.SetParent(root.transform, false);
                YakimaTankTrackScrubProbe probe = UdonSharpUndo.AddComponent<YakimaTankTrackScrubProbe>(effects);
                probe.display = animator;
                probe.leftLayer = 0;
                probe.leftState = LeftState;
                probe.rightLayer = 1;
                probe.rightState = RightState;
                UdonSharpEditorUtility.CopyProxyToUdon(probe);
                UdonSharpEditorUtility.GetBackingUdonBehaviour(probe).SyncMethod = Networking.SyncType.None;
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
