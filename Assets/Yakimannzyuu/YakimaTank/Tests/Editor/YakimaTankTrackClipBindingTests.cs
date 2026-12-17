using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// #17 E1：履帯のクリップを Unity の API で組んだときのバインド・キー・ループと、正規の出力の上書きを、
    /// 実際に生成した車両の Model 階層で確かめる。生成器（E2〜E4）はまだないので、API を直接呼ぶ。
    /// Animation ウィンドウの画面で手打ちしたクリップとの比較と、開発用モデルでの見た目は、人の確認（TASKS の E1）。
    /// </summary>
    public class YakimaTankTrackClipBindingTests
    {
        // 空白と「.」を含む名前でも、プロパティ名が blendShape.<実名> のままになるかを見る。
        private const string ShapeA = "Track A";
        private const string ShapeB = "Track.B";
        private const string Untouched = "Untouched";
        private const string ChildPath = "Hull/Track";
        private const float Tolerance = 0.01f;

        private TestWorkspace _workspace;
        private YakimaTankSetupSettingsV0_8 _settings;
        private GameObject _vehicle;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _settings = _workspace.CreateSettings(CreateTrackedModel(_workspace));
            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
            _vehicle = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            _workspace.Dispose();
        }

        [Test]
        public void APIで組んだバインドは生成車両のルートからのパスになりAnimationウィンドウの候補と記録と同じで対象のRendererに結び付く([Values(true, false)] bool onModelRoot)
        {
            Transform target = _vehicle.transform.Find(TargetPath(onModelRoot));
            var renderer = target.GetComponent<SkinnedMeshRenderer>();
            EditorCurveBinding binding = Binding(TargetPath(onModelRoot), ShapeB);

            Assert.That(AnimationUtility.CalculateTransformPath(target, _vehicle.transform), Is.EqualTo(onModelRoot ? "Model" : "Model/Hull/Track"));
            Assert.That(binding.propertyName, Is.EqualTo("blendShape.Track.B"));

            // Animation ウィンドウの「Add Property」が並べる候補。
            EditorCurveBinding[] offered = AnimationUtility.GetAnimatableBindings(target.gameObject, _vehicle);
            Assert.That(offered.Select(Key), Does.Contain(Key(binding)), "Add Property の候補にない");

            // 録画モードで重みを変えたときに、Animation ウィンドウが記録するバインド。
            var modification = new PropertyModification
            {
                target = renderer,
                propertyPath = $"m_BlendShapeWeights.Array.data[{renderer.sharedMesh.GetBlendShapeIndex(ShapeB)}]",
                value = "50"
            };
            Type valueType = AnimationUtility.PropertyModificationToEditorCurveBinding(modification, _vehicle, out EditorCurveBinding recorded);
            Assert.That(Key(recorded), Is.EqualTo(Key(binding)), "録画で記録されるバインドと違う");
            Debug.Log($"[E1] 録画のバインド {Key(recorded)}（戻り値の型 {valueType}）");

            Assert.That(AnimationUtility.GetAnimatedObject(_vehicle, binding), Is.SameAs(renderer));
            Assert.That(AnimationUtility.GetEditorCurveValueType(_vehicle, binding), Is.EqualTo(typeof(float)));
        }

        [Test]
        public void 位相のキーは保存して読み直してもバインドと線形の接線とループを保ち端点と中点で重みがポーズどおりになる([Values(true, false)] bool onModelRoot)
        {
            // 全部 0 の基準姿勢 → A だけ 100 → B だけ 100 → 先頭と同じ、を 0・1/3・2/3・1 秒に置く。
            float[] times = { 0f, 1f / 3f, 2f / 3f, 1f };
            float[] a = { 0f, 100f, 0f, 0f };
            float[] b = { 0f, 0f, 100f, 0f };
            string path = _workspace.Folder + "/Track_L.anim";
            string rendererPath = TargetPath(onModelRoot);
            AssetDatabase.CreateAsset(BuildClip("Track_L", rendererPath, times, (ShapeA, a), (ShapeB, b)), path);

            AnimationClip clip = ReloadClip(path);

            Assert.That(AnimationUtility.GetCurveBindings(clip).Select(Key), Is.EquivalentTo(new[] { Key(Binding(rendererPath, ShapeA)), Key(Binding(rendererPath, ShapeB)) }));
            Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip), Is.Empty);
            Assert.That(AnimationUtility.GetAnimationEvents(clip), Is.Empty);
            Assert.That(clip.legacy, Is.False);
            Assert.That(clip.length, Is.EqualTo(1f));
            Assert.That(AnimationUtility.GetAnimationClipSettings(clip).loopTime, Is.True);
            Assert.That(clip.isLooping, Is.True);
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            {
                AssertLinear(AnimationUtility.GetEditorCurve(clip, binding), times, binding.propertyName);
            }

            float[] sampled = { 0f, 1f / 6f, 1f / 3f, 0.5f, 2f / 3f, 5f / 6f, 1f };
            float[] expectedA = { 0f, 50f, 100f, 50f, 0f, 0f, 0f };
            float[] expectedB = { 0f, 0f, 0f, 50f, 100f, 50f, 0f };
            Weights[] weights = Sample(clip, onModelRoot, sampled);
            for (int i = 0; i < sampled.Length; i++)
            {
                AssertWeights(weights[i], expectedA[i], expectedB[i], $"{sampled[i]:F4} 秒");
            }

            Debug.Log($"[E1] {rendererPath} のクリップ：フレームレート {clip.frameRate}、長さ {clip.length}、ループ {clip.isLooping}");
        }

        [Test]
        public void 先頭と終端の重みが違う1ピッチ型は戻しのキーなしで0秒に0と1秒に100だけを持ち途中は線形になる()
        {
            float[] times = { 0f, 1f };
            string path = _workspace.Folder + "/Track_L.anim";
            AssetDatabase.CreateAsset(BuildClip("Track_L", ChildRendererPath, times, (ShapeA, new[] { 0f, 100f })), path);

            AnimationClip clip = ReloadClip(path);

            AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, Binding(ChildRendererPath, ShapeA));
            Assert.That(curve.keys.Select(k => k.value), Is.EqualTo(new[] { 0f, 100f }), "戻しのキーが入った");
            AssertLinear(curve, times, ShapeA);
            Weights[] weights = Sample(clip, false, new[] { 0f, 0.5f, 0.99f, 1f });
            AssertWeights(weights[0], 0f, 0f, "0 秒");
            AssertWeights(weights[1], 50f, 0f, "0.5 秒");
            AssertWeights(weights[2], 99f, 0f, "0.99 秒");

            // 実行時の位相は [0, 1) なので、1 秒ちょうどの評価は合否に入れずに記録だけ残す。
            Debug.Log($"[E1] 1ピッチ型を 1 秒で評価した重み {weights[3].A}（カーブの値 {curve.Evaluate(1f)}）");
        }

        [Test]
        public void フレームの境目にない時刻のキーは保存して読み直しても時刻が丸められない()
        {
            float[] times = Enumerable.Range(0, 8).Select(i => i / 7f).ToArray();
            float[] values = times.Select((_, i) => i == 7 ? 0f : i * 10f).ToArray();
            string path = _workspace.Folder + "/Track_L.anim";
            AssetDatabase.CreateAsset(BuildClip("Track_L", ChildRendererPath, times, (ShapeA, values)), path);

            AnimationClip clip = ReloadClip(path);

            AssertLinear(AnimationUtility.GetEditorCurve(clip, Binding(ChildRendererPath, ShapeA)), times, ShapeA);
            Weights[] weights = Sample(clip, false, new[] { 1.5f / 7f });
            AssertWeights(weights[0], 15f, 0f, "1.5/7 秒");
        }

        [Test]
        public void 保存したクリップのキーを書き換えて保存し直すとGUIDとlocal_file_IDを変えずに書き換えた値で読み直せる()
        {
            float[] times = { 0f, 1f / 3f, 2f / 3f, 1f };
            string path = _workspace.Folder + "/Track_L.anim";
            AssetDatabase.CreateAsset(BuildClip("Track_L", ChildRendererPath, times, (ShapeA, new[] { 0f, 100f, 0f, 0f })), path);
            AnimationClip clip = ReloadClip(path);
            (string guid, long localId) before = Ids(clip);

            EditorCurveBinding binding = Binding(ChildRendererPath, ShapeA);
            AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
            curve.MoveKey(1, new Keyframe(times[1], 80f));
            SetLinear(curve);
            AnimationUtility.SetEditorCurve(clip, binding, curve);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            AnimationClip edited = ReloadClip(path);

            Assert.That(Ids(edited), Is.EqualTo(before));
            Assert.That(AnimationUtility.GetEditorCurve(edited, binding).keys[1].value, Is.EqualTo(80f));
            AssertWeights(Sample(edited, false, new[] { 1f / 6f })[0], 40f, 0f, "1/6 秒");
            Debug.Log($"[E1] キーの書き換えの前後 GUID {before.guid}・local file ID {before.localId} → {Ids(edited).guid}・{Ids(edited).localId}");
        }

        [Test]
        public void 正規の出力をCopySerializedで全置換するとGUIDとlocal_file_IDと設定からの参照を保ち前のカーブとイベントが残らない()
        {
            float[] times = { 0f, 1f / 3f, 2f / 3f, 1f };
            string path = _workspace.Folder + "/Track_L.anim";
            AnimationClip first = BuildClip("Track_L", ChildRendererPath, times, (ShapeA, new[] { 0f, 100f, 0f, 0f }), (ShapeB, new[] { 0f, 0f, 100f, 0f }));
            AnimationUtility.SetAnimationEvents(first, new[] { new AnimationEvent { time = 0.5f, functionName = "Old" } });
            AssetDatabase.CreateAsset(first, path);
            _settings.leftTrackClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            TestWorkspace.Save(_settings);
            AnimationClip existing = ReloadClip(path);
            (string guid, long localId) before = Ids(existing);
            Assert.That(AnimationUtility.GetAnimationEvents(existing), Has.Length.EqualTo(1), "前のイベントが保存されていない（判定にならない）");

            AnimationClip replacement = BuildClip("Track_L", ChildRendererPath, new[] { 0f, 1f }, (ShapeA, new[] { 0f, 100f }));
            EditorUtility.CopySerialized(replacement, existing);
            Object.DestroyImmediate(replacement);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssetIfDirty(existing);
            AnimationClip replaced = ReloadClip(path);
            YakimaTankSetupSettingsV0_8 settings = TestWorkspace.Reload(_settings);

            Assert.That(Ids(replaced), Is.EqualTo(before));
            Assert.That(settings.leftTrackClip, Is.SameAs(replaced));
            Assert.That(replaced.name, Is.EqualTo("Track_L"));
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(path), Has.Length.EqualTo(1));
            Assert.That(AnimationUtility.GetCurveBindings(replaced).Select(Key), Is.EquivalentTo(new[] { Key(Binding(ChildRendererPath, ShapeA)) }));
            Assert.That(AnimationUtility.GetAnimationEvents(replaced), Is.Empty);
            Assert.That(AnimationUtility.GetAnimationClipSettings(replaced).loopTime, Is.True);

            // 前の B のカーブが実行時のデータに残っていれば、評価で B が 0 に戻る。
            Weights weights = Sample(replaced, false, new[] { 0.5f }, renderer => renderer.SetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(ShapeB), 30f))[0];
            Assert.That(weights.A, Is.EqualTo(50f).Within(Tolerance));
            Assert.That(weights.B, Is.EqualTo(30f), "前の B のカーブが評価に残った");
            Debug.Log($"[E1] 全置換の前後 GUID {before.guid}・local file ID {before.localId} → {Ids(replaced).guid}・{Ids(replaced).localId}");
        }

        private static string ChildRendererPath => TargetPath(false);

        private static string TargetPath(bool onModelRoot)
        {
            return onModelRoot ? YakimaTankSetupService.ModelName : YakimaTankSetupService.ModelName + "/" + ChildPath;
        }

        private static EditorCurveBinding Binding(string rendererPath, string shape)
        {
            return EditorCurveBinding.FloatCurve(rendererPath, typeof(SkinnedMeshRenderer), "blendShape." + shape);
        }

        private static string Key(EditorCurveBinding binding)
        {
            return $"{binding.path}|{binding.type?.FullName}|{binding.propertyName}|{binding.isPPtrCurve}";
        }

        private static AnimationClip BuildClip(string name, string rendererPath, float[] times, params (string shape, float[] values)[] curves)
        {
            var clip = new AnimationClip { name = name };
            foreach ((string shape, float[] values) in curves)
            {
                var curve = new AnimationCurve(times.Select((time, i) => new Keyframe(time, values[i])).ToArray());
                SetLinear(curve);
                AnimationUtility.SetEditorCurve(clip, Binding(rendererPath, shape), curve);
            }

            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;
        }

        private static void SetLinear(AnimationCurve curve)
        {
            for (int i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
            }
        }

        private static void AssertLinear(AnimationCurve curve, float[] times, string what)
        {
            Assert.That(curve.keys.Select(k => k.time), Is.EqualTo(times), what + " のキーの時刻");
            for (int i = 0; i < curve.length; i++)
            {
                Assert.That(AnimationUtility.GetKeyLeftTangentMode(curve, i), Is.EqualTo(AnimationUtility.TangentMode.Linear), $"{what} のキー {i} の左の接線");
                Assert.That(AnimationUtility.GetKeyRightTangentMode(curve, i), Is.EqualTo(AnimationUtility.TangentMode.Linear), $"{what} のキー {i} の右の接線");
            }
        }

        /// <summary>メモリの中のクリップを捨て、ファイルから読み直す。</summary>
        private static AnimationClip ReloadClip(string path)
        {
            Resources.UnloadAsset(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        private static (string guid, long localId) Ids(Object asset)
        {
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId), Is.True);
            return (guid, localId);
        }

        private sealed class Weights
        {
            public float A;
            public float B;
            public float Untouched;
            public float Other;
        }

        /// <summary>
        /// 生成した車両を Prefab のまま開いて、時刻ごとに評価した重みを返す。Other は、もう一方の Renderer の重みの最大。
        /// Prefab の資産そのものを評価すると、資産の重みが書き換わるので使わない。
        /// </summary>
        private Weights[] Sample(AnimationClip clip, bool onModelRoot, float[] times, Action<SkinnedMeshRenderer> prepare = null)
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            try
            {
                var target = contents.transform.Find(TargetPath(onModelRoot)).GetComponent<SkinnedMeshRenderer>();
                var other = contents.transform.Find(TargetPath(!onModelRoot)).GetComponent<SkinnedMeshRenderer>();
                prepare?.Invoke(target);
                return times.Select(time =>
                {
                    clip.SampleAnimation(contents, time);
                    return new Weights
                    {
                        A = Weight(target, ShapeA),
                        B = Weight(target, ShapeB),
                        Untouched = Weight(target, Untouched),
                        Other = new[] { ShapeA, ShapeB, Untouched }.Max(shape => Weight(other, shape))
                    };
                }).ToArray();
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        private static float Weight(SkinnedMeshRenderer renderer, string shape)
        {
            return renderer.GetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(shape));
        }

        private static void AssertWeights(Weights actual, float a, float b, string at)
        {
            Assert.That(actual.A, Is.EqualTo(a).Within(Tolerance), $"{at} の {ShapeA}");
            Assert.That(actual.B, Is.EqualTo(b).Within(Tolerance), $"{at} の {ShapeB}");
            Assert.That(actual.Untouched, Is.Zero, $"{at}：キーのないシェイプが動いた");
            Assert.That(actual.Other, Is.Zero, $"{at}：もう一方の Renderer が動いた");
        }

        /// <summary>
        /// TestWorkspace の戦車のモデルに、3 つのシェイプを持つ同じメッシュの SkinnedMeshRenderer を 2 つ足す。
        /// 1 つはモデルのルート自身（バインドのパスが Model）、もう 1 つは車体の子（Model/Hull/Track）。
        /// メッシュは小さくして、車体と全体の範囲を変えない。
        /// </summary>
        private static GameObject CreateTrackedModel(TestWorkspace workspace)
        {
            string path = AssetDatabase.GetAssetPath(workspace.CreateModel());
            Mesh mesh = CreateMesh(workspace.Folder + "/TrackMesh.asset");
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                contents.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                GameObject track = ObjectFactory.CreateGameObject(contents.scene, HideFlags.None, "Track");
                track.transform.SetParent(contents.transform.Find("Hull"), false);
                track.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        private static Mesh CreateMesh(string path)
        {
            var mesh = new Mesh { name = "TrackMesh" };
            mesh.vertices = new[] { Vector3.zero, new Vector3(0.1f, 0f, 0f), new Vector3(0f, 0.1f, 0f) };
            mesh.triangles = new[] { 0, 1, 2 };
            Vector3[] delta = { Vector3.forward * 0.01f, Vector3.forward * 0.01f, Vector3.forward * 0.01f };
            foreach (string shape in new[] { ShapeA, ShapeB, Untouched })
            {
                mesh.AddBlendShapeFrame(shape, 100f, delta, null, null);
            }

            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
    }
}
