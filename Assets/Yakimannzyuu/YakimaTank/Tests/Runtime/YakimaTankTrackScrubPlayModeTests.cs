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
    /// #14 T1：Udon から、車両ルートの表示用 Animator（左右 2 レイヤー・各 1 状態）を Animator.Play(int, int, float) でスクラブできるか。
    /// 構成は基本演出 SPEC「履帯クリップのスクラブ方式」の採用案（レイヤーウェイト 1・遷移なし・状態速度 0・Write Defaults オフ・Root Motion オフ）。
    /// 位相は Udon の変数ではなく、SkinnedMeshRenderer の実際の blendShape の重みで読む。クリップは位相 0→1 で重み 0→100 の直線なので、重み = 100 × 位相。
    /// クリップは #17 の生成器を使わずにここで組む。T7 は同じバインド（車両ルートから Model/…、SkinnedMeshRenderer、blendShape.*）を作ればよい。
    /// 右のクリップは左の 2 倍の長さにし、位相が秒ではなく正規化した時間として効くことも同時に見る。
    /// </summary>
    public class YakimaTankTrackScrubPlayModeTests : ClientSimTestBase, IPrebuildSetup, IPostBuildCleanup
    {
        private const string WorkspaceName = "TrackScrub";
        private const string RendererPath = "Model/Hull";
        private const string LeftShape = "LeftTrack";
        private const string RightShape = "RightTrack";
        private const string OriginalShape = "Original";
        private const float OriginalWeight = 40f;
        private const float Tolerance = 0.5f;
        private const int FrameLimit = 10;

        private static readonly int LeftState = Animator.StringToHash("Left.Track");
        private static readonly int RightState = Animator.StringToHash("Right.Track");

        private GameObject _vehicle;
        private UdonBehaviour _probe;
        private SkinnedMeshRenderer _renderer;
        private float _left;
        private float _right;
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
            AnimationClip left = Ramp(folder + "/Left.anim", LeftShape, 1f);
            AnimationClip right = Ramp(folder + "/Right.anim", RightShape, 2f);
            AnimatorController both = Display(folder + "/Both.controller", left, right);
            AnimatorController leftOnly = Display(folder + "/LeftOnly.controller", left, null);
            AnimatorController original = Original(folder + "/Original.controller", folder + "/Original.anim");
            SaveVehicle(folder + "/Both.prefab", mesh, both, null);
            SaveVehicle(folder + "/LeftOnly.prefab", mesh, leftOnly, null);
            SaveVehicle(folder + "/WithOriginal.prefab", mesh, both, original);
            AssetDatabase.SaveAssets();
        }

        public void Cleanup()
        {
            new TestWorkspace(WorkspaceName).Dispose();
            TestWorkspace.DeleteRootIfEmpty();
        }

        [UnityTest]
        public IEnumerator 左右を同じフレームで別々の位相にし片側だけ変え保持し逆に送れる()
        {
            yield return Spawn("Both");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Scrub("左を保ったまま右だけ 0.50", null, 0.50f);
            yield return Hold("Play を呼ばずに保持", false);
            yield return Hold("同じ位相を毎フレーム入れて保持", true);
            yield return Scrub("右を逆に送る 0.50→0.40", null, 0.40f);
            yield return Scrub("右を逆に送る 0.40→0.10", null, 0.10f);
            yield return Scrub("右を逆に送って 0 をまたぐ 0.10→0.90", null, 0.90f);
            yield return Scrub("左右とも逆に送る (0.05, 0.70)", 0.05f, 0.70f);
        }

        [UnityTest]
        public IEnumerator 片側の素材がなくても他側が動く()
        {
            yield return Spawn("LeftOnly");
            _rightAnimated = false;
            yield return Scrub("右は素材なしで両側に Play (0.30, 0.60)", 0.30f, 0.60f);
            yield return Scrub("左だけ Play 0.80", 0.80f, null);
            yield return Scrub("左だけ逆に送る 0.80→0.20", 0.20f, null);
        }

        [UnityTest]
        public IEnumerator 元のモデルのAnimatorと一緒に動く()
        {
            yield return Spawn("WithOriginal");
            _checkOriginal = true;
            Animator own = _vehicle.transform.Find("Model").GetComponent<Animator>();
            Assert.That(own.runtimeAnimatorController.name, Is.EqualTo("Original"), "元のモデルの Controller が置き換わった");
            Assert.That(Weight(OriginalShape), Is.EqualTo(OriginalWeight).Within(Tolerance), "Play の前から、元の Controller の値が出ていない");
            yield return Scrub("(0.25, 0.75)", 0.25f, 0.75f);
            yield return Scrub("左を保ったまま右だけ 0.50", null, 0.50f);
            yield return Hold("Play を呼ばずに保持", false);
            yield return Scrub("右を逆に送って 0 をまたぐ 0.50→0.90", null, 0.90f);
        }

        private IEnumerator Spawn(string name)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/" + name + ".prefab");
            Assert.That(prefab, Is.Not.Null, "試験の車両がない: " + name);
            _vehicle = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity);
            _probe = _vehicle.transform.Find("Effects").GetComponent<UdonBehaviour>();
            Assert.That(UdonSharpEditorUtility.GetUdonSharpBehaviourType(_probe), Is.EqualTo(typeof(YakimaTankTrackScrubProbe)), "試験の Udon がない");
            _renderer = _vehicle.transform.Find(RendererPath).GetComponent<SkinnedMeshRenderer>();
            _left = 0f;
            _right = 0f;
            _rightAnimated = true;
            _checkOriginal = false;

            float deadline = Time.realtimeSinceStartup + 20f;
            while (!Flag(nameof(YakimaTankTrackScrubProbe.ready)) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Flag(nameof(YakimaTankTrackScrubProbe.ready)), Is.True, "試験の Udon が動き出さない");

            // 既定の状態（位相 0）が一度評価されてから始める。
            for (int i = 0; i < 3; i++)
            {
                yield return null;
            }

            Assert.That(Matches(), Is.True, "Play の前の重みが位相 0 と合わない。" + Describe());
        }

        /// <summary>
        /// 位相を入れ、Udon の Update が Play を呼んだフレームから、Renderer の重みが位相どおりになるまでのフレーム数を記録する。
        /// 両側を変えたときは、片側だけ先に変わったフレームがないことも確かめる（同じフレームで左右とも評価されること）。
        /// </summary>
        private IEnumerator Scrub(string step, float? left, float? right)
        {
            bool bothChanged = left.HasValue && right.HasValue && _rightAnimated && left.Value != _left && right.Value != _right;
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

            int before = PlayCount;
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.requested), true);

            float deadline = Time.realtimeSinceStartup + 5f;
            while (PlayCount == before && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(PlayCount, Is.GreaterThan(before), step + "：Udon の Update が Play まで進まない");
            int playedFrame = Time.frameCount;
            int matchedFrame = -1;
            int splitFrames = 0;
            for (int i = 0; i <= FrameLimit && matchedFrame < 0; i++)
            {
                if (i > 0)
                {
                    yield return null;
                }

                bool leftOk = Near(LeftShape, 100f * _left);
                bool rightOk = Near(RightShape, ExpectedRight);
                if (leftOk && rightOk && OriginalOk)
                {
                    matchedFrame = Time.frameCount;
                }
                else if (bothChanged && leftOk != rightOk)
                {
                    splitFrames++;
                }
            }

            Assert.That(matchedFrame, Is.Not.EqualTo(-1), $"{step}：{FrameLimit} フレーム待っても重みが位相どおりにならない。{Describe()}");
            Assert.That(splitFrames, Is.Zero, $"{step}：左右の片側だけが先に変わったフレームが {splitFrames} 回あった");
            Debug.Log($"[T1] {step}：Play を呼んだ Update から {matchedFrame - playedFrame} フレーム後に位相どおり。{Describe()}");
        }

        private IEnumerator Hold(string step, bool continuous)
        {
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.playLeft), true);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.playRight), true);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.leftPhase), _left);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.rightPhase), _right);
            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.continuous), continuous);
            int before = PlayCount;
            for (int i = 0; i < 5; i++)
            {
                yield return null;
                Assert.That(Matches(), Is.True, $"{step}：{i + 1} フレーム目に重みが動いた。{Describe()}");
            }

            _probe.SetProgramVariable(nameof(YakimaTankTrackScrubProbe.continuous), false);
            if (continuous)
            {
                Assert.That(PlayCount, Is.GreaterThan(before), step + "：Udon が Play を呼んでいない（保持の確かめにならない）");
            }

            Debug.Log($"[T1] {step}：5 フレームのあいだ位相どおり（Play {PlayCount - before} 回）。{Describe()}");
        }

        private int PlayCount => (int)_probe.GetProgramVariable(nameof(YakimaTankTrackScrubProbe.playCount));

        private bool Flag(string name)
        {
            return _probe.GetProgramVariable(name) is bool value && value;
        }

        /// <summary>素材のない側は Animator が書かないので、メッシュの初期値 0 のまま。</summary>
        private float ExpectedRight => _rightAnimated ? 100f * _right : 0f;

        private bool OriginalOk => !_checkOriginal || Near(OriginalShape, OriginalWeight);

        private bool Matches()
        {
            return Near(LeftShape, 100f * _left) && Near(RightShape, ExpectedRight) && OriginalOk;
        }

        private bool Near(string shape, float expected)
        {
            return Mathf.Abs(Weight(shape) - expected) <= Tolerance;
        }

        private float Weight(string shape)
        {
            return _renderer.GetBlendShapeWeight(_renderer.sharedMesh.GetBlendShapeIndex(shape));
        }

        private string Describe()
        {
            string text = $"左 {Weight(LeftShape):F2}（期待 {100f * _left:F2}）、右 {Weight(RightShape):F2}（期待 {ExpectedRight:F2}）";
            return _checkOriginal ? text + $"、元 {Weight(OriginalShape):F2}（期待 {OriginalWeight:F2}）" : text;
        }

        private static Mesh CreateMesh(string path)
        {
            var mesh = new Mesh { name = "Track" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2 };
            Vector3[] delta = { Vector3.forward, Vector3.forward, Vector3.forward };
            foreach (string shape in new[] { LeftShape, RightShape, OriginalShape })
            {
                mesh.AddBlendShapeFrame(shape, 100f, delta, null, null);
            }

            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        /// <summary>位相 0→1 で重み 0→100。ループにするのは、製品の履帯クリップと同じ設定で試すため。</summary>
        private static AnimationClip Ramp(string path, string shape, float length)
        {
            var clip = new AnimationClip { name = Path.GetFileNameWithoutExtension(path) };
            EditorCurveBinding binding = EditorCurveBinding.FloatCurve(RendererPath, typeof(SkinnedMeshRenderer), "blendShape." + shape);
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Linear(0f, 0f, length, 100f));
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

        /// <summary>左右のレイヤーに 1 状態ずつ。right が null なら、右の状態は素材なし（モデルに右の履帯がない場合）。</summary>
        private static AnimatorController Display(string path, AnimationClip left, AnimationClip right)
        {
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AnimatorControllerLayer[] layers = controller.layers;
            layers[0].name = "Left";
            controller.layers = layers;
            controller.AddLayer("Right");
            layers = controller.layers;
            layers[1].defaultWeight = 1f;
            controller.layers = layers;
            AddTrackState(controller.layers[0].stateMachine, left);
            AddTrackState(controller.layers[1].stateMachine, right);
            return controller;
        }

        private static void AddTrackState(AnimatorStateMachine machine, AnimationClip clip)
        {
            AnimatorState state = machine.AddState("Track");
            state.motion = clip;
            state.speed = 0f;
            state.writeDefaultValues = false;
            machine.defaultState = state;
        }

        /// <summary>モデルの元の Controller の代わり。読み込んだモデルによくある Write Defaults オンのまま、左右とは別のシェイプを動かす。</summary>
        private static AnimatorController Original(string path, string clipPath)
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
            return controller;
        }

        private static void SaveVehicle(string path, Mesh mesh, RuntimeAnimatorController display, RuntimeAnimatorController original)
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

                var hull = new GameObject("Hull");
                hull.transform.SetParent(model.transform, false);
                hull.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;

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
