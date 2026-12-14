using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Tsvrc.UdonTestKit;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;
using Yakimannzyuu.YakimaTank.Tests.Udon;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// #15 S2：演出の再生の仕組みを、製品に結線する前に、合成の小さな Prefab と試験用の Udon で確かめる（FX-PFB-01・FX-IMP-01）。
    /// 粒子は ParticleSystem の実際の粒（GetParticles）、音は AudioSource の再生位置と Transform で判定する。
    /// Udon の変数は、要求が処理されたかを分けるためだけに使う。
    /// </summary>
    public class YakimaTankCombatFxPlaybackTests : ClientSimTestBase, IPrebuildSetup, IPostBuildCleanup
    {
        private const string WorkspaceName = "CombatFxPlayback";
        private const string VehicleName = "FxVehicle";
        private const string ContainerName = "ImpactContainer";
        private const string LoopName = "Burning";
        private const string FineName = "Fine";
        private const string InstancedShader = "Particles/Standard Unlit";
        private const string LegacyShader = "Legacy Shaders/Particles/Additive";

        private const int SlotCount = 2;
        private const int CoreCount = 4;
        private const int FineCount = 20;
        // 試験の Editor ではフレームが長くなることがある。判定の途中で単発が終わらないよう、SPEC の目安より長くする。
        private const float ImpactLifetime = 1.5f;
        private const float ImpactClipSeconds = 2f;
        private const float LoopClipSeconds = 2f;
        private const float LoopRate = 20f;
        private const float LodDistance = 50f;
        private const float Tolerance = 0.01f;
        private const int WatchFrames = 5;
        private static readonly Vector3 ContainerLocal = new Vector3(0f, 1f, 0f);

        private GameObject _vehicle;
        private UdonBehaviour _probe;
        private Transform _container;
        private GameObject[] _slots;
        private GameObject _loop;

        public YakimaTankCombatFxPlaybackTests() : base(TestScene.Empty("YakimaTankCombatFxPlaybackTest"))
        {
        }

        private static string Folder => new TestWorkspace(WorkspaceName).Folder;

        /// <summary>Play の中で U# の Prefab を作ると Udon に値が入らないので、Play の前に作る。</summary>
        public void Setup()
        {
            var workspace = new TestWorkspace(WorkspaceName);
            var material = new Material(Shader.Find(InstancedShader)) { name = "Particle" };
            AssetDatabase.CreateAsset(material, workspace.Folder + "/Particle.mat");
            AudioClip impact = workspace.CreateAudioClip("Impact", ImpactClipSeconds);
            AudioClip loop = workspace.CreateAudioClip("Loop", LoopClipSeconds);
            SaveVehicle(workspace.Folder + "/" + VehicleName + ".prefab", material, impact, loop);
            AssetDatabase.SaveAssets();
        }

        public void Cleanup()
        {
            new TestWorkspace(WorkspaceName).Dispose();
            TestWorkspace.DeleteRootIfEmpty();
        }

        /// <summary>聞き手がいないと Unity が毎フレーム警告を出す。基底の UnitySetUp が読み込んだ試験の場に置く。</summary>
        [UnitySetUp]
        public IEnumerator AddListener()
        {
            new GameObject("Listener").AddComponent<AudioListener>();
            yield break;
        }

        [UnityTest]
        public IEnumerator 着弾の粒子と3D音はルートを動かし回しても着弾点に残る()
        {
            yield return Spawn();
            Assert.That(_container.parent, Is.Null, "Start で容器が車両から外れていない");
            Assert.That(Near(_container.position, ContainerLocal), Is.True, "外した容器のワールドの位置が変わった");

            var point = new Vector3(3f, 0.5f, 8f);
            Vector3 normal = new Vector3(0f, 1f, -1f).normalized;
            yield return Impact(point, normal);
            yield return WaitFrames(2);
            AssertPlaying(0, point, normal, CoreCount + FineCount, "着弾の直後");

            // 走行中に着弾した場合と同じく、毎フレーム動かして回す。
            _vehicle.transform.SetPositionAndRotation(new Vector3(40f, 0f, -25f), Quaternion.Euler(0f, 135f, 0f));
            for (int i = 0; i < 10; i++)
            {
                _vehicle.transform.position += new Vector3(1f, 0f, 0.5f);
                _vehicle.transform.Rotate(0f, 10f, 0f);
                yield return null;
                AssertPlaying(0, point, normal, CoreCount + FineCount, $"ルートを動かして {i + 1} フレーム目");
            }

            Assert.That(Near(_container.position, ContainerLocal), Is.True, "ルートと一緒に容器が動いた");
            Debug.Log($"[S2] 着弾の後にルートを 10 フレーム動かし回しても、粒 {CoreCount + FineCount} 個と 3D 音は着弾点 {point} に残った。");
        }

        [UnityTest]
        public IEnumerator 同じスロットを離れた地点で再使用しても前の粒子と音を持ち越さない()
        {
            yield return Spawn();
            var first = new Vector3(5f, 0f, 5f);
            var other = new Vector3(-5f, 0f, 5f);
            var second = new Vector3(5f, 0f, 30f);
            yield return Impact(first, Vector3.up);
            yield return Impact(other, Vector3.up);
            yield return WaitSeconds(0.3f);
            AssertPlaying(0, first, Vector3.up, CoreCount + FineCount, "再使用の前");
            AudioSource audio = Audio(0);
            float before = audio.time;
            Assert.That(before, Is.GreaterThan(0.1f), "再使用の前に、音が進んでいない（頭から鳴り直したかを判定できない）");

            // N+1 回目で先頭のスロットに戻る。
            yield return Impact(second, Vector3.up);
            Assert.That(Int(nameof(YakimaTankCombatFxProbe.nextSlot)), Is.EqualTo(1), "N+1 回目で先頭のスロットを使っていない");
            Assert.That(audio.isPlaying, Is.True, "再使用で音が鳴らない");
            Assert.That(audio.time, Is.LessThan(before), $"再使用で音が頭から鳴り直していない（前 {before:F3} 秒・後 {audio.time:F3} 秒）");
            Assert.That(Near(audio.transform.position, second), Is.True, "再使用した音源が新しい着弾点にない");
            for (int i = 0; i < WatchFrames; i++)
            {
                List<Vector3> left = Positions(_slots[0]).Where(p => !Near(p, second)).ToList();
                Assert.That(left, Is.Empty, $"再使用の {i} フレーム目に、新しい着弾点の外に粒が {left.Count} 個ある（最初の地点の残り）: {string.Join(", ", left.Take(3))}");
                yield return null;
            }

            AssertPlaying(0, second, Vector3.up, CoreCount + FineCount, "再使用の後");
            AssertPlaying(1, other, Vector3.up, CoreCount + FineCount, "再使用していないスロット");
            Debug.Log($"[S2] 同じスロットを {Vector3.Distance(first, second):F0} m 離れた地点で再使用：音は {before:F3} 秒から頭に戻り、{WatchFrames} フレームのあいだ前の地点の粒は 0。");
        }

        [UnityTest]
        public IEnumerator 単発は自然に終わってもスロットは有効のまま残り次の使用で頭から再生する()
        {
            yield return Spawn();
            var first = new Vector3(0f, 0f, 10f);
            yield return Impact(first, Vector3.up);
            yield return WaitSeconds(Mathf.Max(ImpactLifetime, ImpactClipSeconds) + 0.3f);
            Assert.That(_slots[0].activeSelf, Is.True, "単発が終わった後にスロットが無効になった（Stop Action が効いた）");
            Assert.That(Positions(_slots[0]), Is.Empty, "単発が終わった後に粒が残った（Loop が効いた）");
            Assert.That(Audio(0).isPlaying, Is.False, "単発が終わった後に音が鳴り続けている");

            yield return Impact(new Vector3(0f, 0f, 20f), Vector3.up);
            var again = new Vector3(10f, 0f, 10f);
            yield return Impact(again, Vector3.up);
            yield return WaitFrames(2);
            AssertPlaying(0, again, Vector3.up, CoreCount + FineCount, "終わったスロットの再使用");
            Assert.That(Audio(0).time, Is.LessThan(0.5f), "終わったスロットの音が頭から鳴っていない");
            Debug.Log("[S2] 単発は粒も音も自然に終わり、スロットは有効のまま残った。次の再使用で頭から再生した。");
        }

        [UnityTest]
        public IEnumerator ループは有効のまま有効化し直しても頭出しせず止めて出し直すと前の粒子を残さない()
        {
            yield return Spawn();
            ParticleSystem particles = _loop.GetComponentInChildren<ParticleSystem>(true);
            AudioSource audio = _loop.GetComponent<AudioSource>();
            yield return Loop(true);
            yield return WaitSeconds(0.4f);
            float particleTime = particles.time;
            float audioTime = audio.time;
            Assert.That(particles.particleCount, Is.GreaterThan(0), "ループの粒が出ていない");
            Assert.That(audioTime, Is.GreaterThan(0.1f), "ループの音が進んでいない（頭出しを判定できない）");

            // HP 0 を繰り返し受けた場合。有効なものを有効にしても OnEnable は走らないはず。
            yield return Loop(true);
            Assert.That(particles.time, Is.GreaterThanOrEqualTo(particleTime), $"有効化し直しで粒子が頭に戻った（前 {particleTime:F3}・後 {particles.time:F3}）");
            Assert.That(audio.time, Is.GreaterThanOrEqualTo(audioTime), $"有効化し直しで音が頭に戻った（前 {audioTime:F3}・後 {audio.time:F3}）");

            // 復活で止め、離れた地点へ出し直してから、また破壊された場合。
            yield return Loop(false);
            Assert.That(audio.isPlaying, Is.False, "止めた後も音が鳴っている");
            var respawn = new Vector3(100f, 0f, 0f);
            _vehicle.transform.position = respawn;
            yield return null;
            yield return Loop(true);
            Assert.That(audio.time, Is.LessThan(audioTime), "出し直した後の音が頭から鳴っていない");

            // ループは少しずつ放出するので、フレームの数ではなく時間で見る。
            float end = Time.time + 0.3f;
            for (int i = 0; i < WatchFrames || Time.time < end; i++)
            {
                List<Vector3> left = Positions(_loop).Where(p => Vector3.Distance(p, respawn) > 1f).ToList();
                Assert.That(left, Is.Empty, $"出し直しの {i} フレーム目に、前の地点の粒が {left.Count} 個ある: {string.Join(", ", left.Take(3))}");
                yield return null;
            }

            Assert.That(particles.particleCount, Is.GreaterThan(0), "出し直した後にループの粒が出ていない");
            Debug.Log($"[S2] ループは有効化し直しで頭出しせず（粒子 {particleTime:F3} 秒→再要求の後も進む）、止めて 100 m 先で出し直すと 0.3 秒のあいだ前の地点の粒は 0。");
        }

        [UnityTest]
        public IEnumerator 遠くで発火した着弾は細かい粒を出さず実粒子数が減る()
        {
            yield return Spawn();
            var viewer = new GameObject("Viewer").transform;
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.viewer), viewer);
            var near = new Vector3(0f, 0f, LodDistance * 0.5f);
            var far = new Vector3(0f, 0f, LodDistance * 4f);
            yield return Impact(near, Vector3.up);
            yield return Impact(far, Vector3.up);
            yield return WaitFrames(2);
            AssertPlaying(0, near, Vector3.up, CoreCount + FineCount, "近くの着弾");
            AssertPlaying(1, far, Vector3.up, CoreCount, "遠くの着弾");
            Assert.That(_slots[1].GetComponentsInChildren<ParticleSystemRenderer>().All(r => r.enabled), Is.True, "遠くの核の粒の Renderer が隠れた");

            // 単発は発火した時の距離で決める。再生中に近づいても足さない。
            viewer.position = far;
            yield return WaitFrames(3);
            AssertPlaying(1, far, Vector3.up, CoreCount, "再生中に近づいた後");

            // 再使用のたびに選び直す。細かい粒を出したスロットは遠くで切り、切ったスロットは近くで戻す。
            Vector3 beside = far + Vector3.right;
            yield return Impact(near, Vector3.up);
            yield return Impact(beside, Vector3.up);
            yield return WaitFrames(2);
            AssertPlaying(0, near, Vector3.up, CoreCount, "遠くなった地点で再使用したスロット 0");
            AssertPlaying(1, beside, Vector3.up, CoreCount + FineCount, "視点のそばで再使用したスロット 1");
            Debug.Log($"[S2] 距離 LOD：{LodDistance} m 以内は {CoreCount + FineCount} 個、{LodDistance * 4f} m 先は実粒子 {CoreCount} 個（核だけ）。再生中に近づいても増えない。");
        }

        [UnityTest]
        public IEnumerator メッシュの粒は対象のシェーダーでGPUインスタンシングできる()
        {
            yield return Spawn();
            ParticleSystemRenderer[] renderers = _container.GetComponentsInChildren<ParticleSystemRenderer>(true)
                .Concat(_loop.GetComponentsInChildren<ParticleSystemRenderer>(true)).ToArray();
            Assert.That(renderers.Length, Is.EqualTo(SlotCount * 2 + 1), "試験の Prefab の粒の数");
            foreach (ParticleSystemRenderer renderer in renderers)
            {
                string at = renderer.transform.parent.name + "/" + renderer.name;
                Assert.That(renderer.renderMode, Is.EqualTo(ParticleSystemRenderMode.Mesh), at + "：メッシュの粒でない");
                Assert.That(renderer.mesh.GetIndexCount(0) / 3, Is.EqualTo(12), at + "：12 三角形の立方体でない");
                Assert.That(renderer.sharedMaterial.shader.name, Is.EqualTo(InstancedShader), at + "：対象のシェーダーでない");
                Assert.That(renderer.enableGPUInstancing, Is.True, at + "：GPU インスタンシングを切っている");
                Assert.That(renderer.supportsMeshInstancing, Is.True, at + "：GPU インスタンシングで描けない");
            }

            // 対照。インスタンシングのないシェーダーでは false になることで、判定が素通りしていないことを示す。
            Shader legacy = Shader.Find(LegacyShader);
            Assert.That(legacy, Is.Not.Null, "対照のシェーダーがない: " + LegacyShader);
            ParticleSystemRenderer sample = renderers[0];
            Material original = sample.sharedMaterial;
            var control = new Material(legacy);
            sample.sharedMaterial = control;
            bool legacySupports = sample.supportsMeshInstancing;
            sample.sharedMaterial = original;
            Object.Destroy(control);
            Assert.That(legacySupports, Is.False, "対照のシェーダーでもインスタンシングできると出た（判定にならない）");
            Debug.Log($"[S2] {InstancedShader} の 12 三角形のメッシュ粒は supportsMeshInstancing = true（対照の {LegacyShader} は false）。");
        }

        [UnityTest]
        public IEnumerator 車両を無効化すると着弾を止め有効化し直しても容器は1つ()
        {
            yield return Spawn();
            var first = new Vector3(0f, 0f, 10f);
            yield return Impact(first, Vector3.up);
            yield return WaitFrames(2);
            AssertPlaying(0, first, Vector3.up, CoreCount + FineCount, "無効化の前");

            _vehicle.SetActive(false);
            Assert.That(_slots.Any(slot => slot.activeSelf), Is.False, "車両を無効にしてもスロットが有効のまま");
            Assert.That(Audio(0).isPlaying, Is.False, "車両を無効にしても着弾の音が鳴っている");
            Assert.That(_container.gameObject.activeSelf, Is.False, "車両を無効にしても容器が有効のまま");
            Assert.That(Containers(), Is.EqualTo(1), "車両を無効にした後の容器の数");
            yield return null;

            _vehicle.SetActive(true);
            yield return WaitFrames(2);
            Assert.That(Containers(), Is.EqualTo(1), "有効化し直した後の容器の数（二重化）");
            Assert.That(_container.gameObject.activeSelf, Is.True, "有効化し直しても容器が無効のまま");
            Assert.That(_container.parent, Is.Null, "有効化し直した後に容器が車両に戻った");
            Assert.That(_slots.Any(slot => slot.activeSelf), Is.False, "有効化し直しで、使い終えたスロットが鳴り直した");
            Assert.That(Positions(_container.gameObject), Is.Empty, "有効化し直しで、前の粒が出た");

            var next = new Vector3(0f, 0f, 20f);
            yield return Impact(next, Vector3.up);
            yield return WaitFrames(2);
            AssertPlaying(1, next, Vector3.up, CoreCount + FineCount, "有効化し直した後の着弾");
            Debug.Log("[S2] 車両の無効化でスロットと容器を止め、有効化し直しても容器は 1 つで、前の着弾は鳴り直さない。");
        }

        [UnityTest]
        public IEnumerator 車両を破棄や出し直しをしても外した容器が孤立しない()
        {
            yield return Spawn();
            yield return Impact(new Vector3(0f, 0f, 10f), Vector3.up);
            yield return WaitFrames(2);
            Assert.That(Containers(), Is.EqualTo(1), "破棄の前の容器の数");

            // YakimaTankPlayTuning の出し直しと同じく、破棄して複製し直す。
            Object.Destroy(_vehicle);
            yield return null;
            Assert.That(Containers(), Is.Zero, "有効な車両を破棄した後に容器が残った");

            yield return Spawn();
            Assert.That(Containers(), Is.EqualTo(1), "出し直した後の容器の数");
            Assert.That(_container.parent, Is.Null, "出し直した車両の容器が外れていない");

            _vehicle.SetActive(false);
            Object.Destroy(_vehicle);
            yield return null;
            Assert.That(Containers(), Is.Zero, "無効にした車両を破棄した後に容器が残った");
            Debug.Log("[S2] 有効な車両・無効にした車両のどちらを破棄しても、外した容器は 0。出し直しても 1 つ。");
        }

        /// <summary>
        /// SPEC §1.5 の「無効化する時に元の管理下に戻す」の確認。Unity は、有効・無効を切り替えている最中の親へ付け替えることを拒む。
        /// 拒まれた結果を記録し、案を「無効化では止めるだけ、破棄で消す」に替える根拠にする。
        /// </summary>
        [UnityTest]
        public IEnumerator 無効化の最中には外した容器を元の親へ戻せない()
        {
            yield return Spawn();
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.returnHomeOnDisable), true);
            var logs = new List<string>();
            void Capture(string message, string stack, LogType type)
            {
                if (type != LogType.Log)
                {
                    logs.Add(type + ": " + message);
                }
            }

            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += Capture;
            try
            {
                _vehicle.SetActive(false);
            }
            finally
            {
                Application.logMessageReceived -= Capture;
            }

            yield return null;
            Debug.Log("[S2] 無効化の最中に元の親へ戻したときのログ：" + (logs.Count == 0 ? "なし" : string.Join(" / ", logs)));
            Assert.That(_container.parent, Is.Null, "無効化の最中に元の親へ戻せた（案を見直す）");
            Assert.That(logs.Any(log => log.IndexOf("parent", StringComparison.OrdinalIgnoreCase) >= 0), Is.True, "Unity が付け替えを拒んだログがない");
        }

        /// <summary>
        /// SDK の Class Exposure Tree と同じ判定（UdonSharp の CompilerUdonInterface）で、Udon に公開されているかを見る。
        /// 採用する操作は公開を必須にし、採用しない候補は結果を記録するだけにする。
        /// </summary>
        [Test]
        public void 採用する再生の操作はUdonに公開されている()
        {
            (string, MemberInfo)[] adopted =
            {
                ("GameObject.SetActive", Method(typeof(GameObject), "SetActive", typeof(bool))),
                ("Transform.SetParent", Method(typeof(Transform), "SetParent", typeof(Transform), typeof(bool))),
                ("Transform.parent", Getter(typeof(Transform), "parent")),
                ("Transform.SetPositionAndRotation", Method(typeof(Transform), "SetPositionAndRotation", typeof(Vector3), typeof(Quaternion))),
                ("Transform.position", Getter(typeof(Transform), "position")),
                ("Quaternion.FromToRotation", Method(typeof(Quaternion), "FromToRotation", typeof(Vector3), typeof(Vector3))),
                ("Vector3.Distance", Method(typeof(Vector3), "Distance", typeof(Vector3), typeof(Vector3))),
                ("Object.Destroy", Method(typeof(Object), "Destroy", typeof(Object))),
            };
            string[] events = { "OnEnable", "OnDisable", "OnDestroy" };
            (string, MemberInfo)[] candidates =
            {
                ("ParticleSystem.Play", Method(typeof(ParticleSystem), "Play")),
                ("ParticleSystem.Stop", Method(typeof(ParticleSystem), "Stop")),
                ("ParticleSystem.Clear", Method(typeof(ParticleSystem), "Clear")),
                ("ParticleSystem.Simulate", Method(typeof(ParticleSystem), "Simulate", typeof(float))),
                ("ParticleSystem.particleCount", Getter(typeof(ParticleSystem), "particleCount")),
                ("ParticleSystem.emission", Getter(typeof(ParticleSystem), "emission")),
                ("EmissionModule.enabled（set）", Setter(typeof(ParticleSystem.EmissionModule), "enabled")),
                ("EmissionModule.rateOverTimeMultiplier（set）", Setter(typeof(ParticleSystem.EmissionModule), "rateOverTimeMultiplier")),
                ("ParticleSystem.main", Getter(typeof(ParticleSystem), "main")),
                ("MainModule.maxParticles（set）", Setter(typeof(ParticleSystem.MainModule), "maxParticles")),
                ("AudioSource.Play", Method(typeof(AudioSource), "Play")),
                ("AudioSource.Stop", Method(typeof(AudioSource), "Stop")),
                ("AudioSource.time", Getter(typeof(AudioSource), "time")),
                ("Networking.LocalPlayer", Getter(typeof(Networking), "LocalPlayer")),
                ("VRCPlayerApi.GetTrackingData", Method(typeof(VRCPlayerApi), "GetTrackingData", typeof(VRCPlayerApi.TrackingDataType))),
            };

            List<string> lines = adopted.Concat(candidates).Select(entry => (Exposed(entry.Item2) ? "○ " : "× ") + entry.Item1).ToList();
            lines.AddRange(events.Select(name => (IsUdonEvent(name) ? "○ " : "× ") + "イベント " + name));
            Debug.Log("[S2] Udon への公開（SDK 3.10.6）：\n" + string.Join("\n", lines));

            Assert.That(adopted.Where(entry => !Exposed(entry.Item2)).Select(entry => entry.Item1), Is.Empty, "採用する操作に、公開されていないものがある");
            Assert.That(events.Where(name => !IsUdonEvent(name)), Is.Empty, "使うイベントに、Udon のイベントでないものがある");

            // 対照。公開されていない操作とイベントが × になることで、判定が素通りしていないことを示す。
            Assert.That(Exposed(Method(typeof(System.IO.File), "Exists", typeof(string))), Is.False, "File.Exists まで公開と出た（判定にならない）");
            Assert.That(IsUdonEvent("OnNotAnUdonEvent"), Is.False, "存在しないイベントまで Udon のイベントと出た（判定にならない）");
        }

        private IEnumerator Spawn()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/" + VehicleName + ".prefab");
            Assert.That(prefab, Is.Not.Null, "試験の車両がない");
            _vehicle = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity);
            _probe = _vehicle.transform.Find("Effects").GetComponent<UdonBehaviour>();
            Assert.That(UdonSharpEditorUtility.GetUdonSharpBehaviourType(_probe), Is.EqualTo(typeof(YakimaTankCombatFxProbe)), "試験の Udon がない");
            _container = _vehicle.transform.Find(ContainerName);
            _slots = Enumerable.Range(0, SlotCount).Select(i => _container.Find("Slot" + i).gameObject).ToArray();
            _loop = _vehicle.transform.Find(LoopName).gameObject;
            yield return WaitUntil(() => Flag(nameof(YakimaTankCombatFxProbe.ready)), "試験の Udon が動き出さない");
        }

        private IEnumerator Impact(Vector3 point, Vector3 normal)
        {
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.impactPoint), point);
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.impactNormal), normal);
            int before = Int(nameof(YakimaTankCombatFxProbe.impactCount));
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.impactRequested), true);
            yield return WaitUntil(() => Int(nameof(YakimaTankCombatFxProbe.impactCount)) > before, "Udon が着弾を処理しない");
        }

        private IEnumerator Loop(bool active)
        {
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.loopActive), active);
            int before = Int(nameof(YakimaTankCombatFxProbe.loopCount));
            _probe.SetProgramVariable(nameof(YakimaTankCombatFxProbe.loopRequested), true);
            yield return WaitUntil(() => Int(nameof(YakimaTankCombatFxProbe.loopCount)) > before, "Udon がループの切り替えを処理しない");
        }

        /// <summary>スロットが着弾点で鳴っていて、実際の粒が数どおり、すべて着弾点にあること。</summary>
        private void AssertPlaying(int slot, Vector3 point, Vector3 normal, int count, string step)
        {
            GameObject target = _slots[slot];
            string at = $"{step}：スロット {slot} の";
            Assert.That(target.activeInHierarchy, Is.True, at + "GameObject が有効でない");
            Assert.That(Near(target.transform.position, point), Is.True, $"{at}位置 {target.transform.position} が着弾点 {point} でない");
            Assert.That(Vector3.Distance(target.transform.up, normal), Is.LessThan(0.001f), $"{at}上 {target.transform.up} が法線 {normal} でない");

            AudioSource audio = Audio(slot);
            Assert.That(audio.isPlaying, Is.True, at + "音が鳴っていない");
            Assert.That(audio.spatialBlend, Is.EqualTo(1f), at + "音が 3D でない");
            Assert.That(Near(audio.transform.position, point), Is.True, $"{at}音源 {audio.transform.position} が着弾点 {point} でない");

            List<Vector3> positions = Positions(target);
            Assert.That(positions.Count, Is.EqualTo(count), at + "実際の粒の数");
            List<Vector3> away = positions.Where(p => !Near(p, point)).ToList();
            Assert.That(away, Is.Empty, $"{at}粒 {away.Count} 個が着弾点の外にある: {string.Join(", ", away.Take(3))}");
        }

        private AudioSource Audio(int slot)
        {
            return _slots[slot].GetComponent<AudioSource>();
        }

        /// <summary>無効の子も含めた、実際に生きている粒のワールドの位置（World Simulation Space）。</summary>
        private static List<Vector3> Positions(GameObject root)
        {
            var positions = new List<Vector3>();
            foreach (ParticleSystem system in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                var buffer = new ParticleSystem.Particle[system.main.maxParticles];
                int count = system.GetParticles(buffer);
                positions.AddRange(buffer.Take(count).Select(particle => particle.position));
            }

            return positions;
        }

        private static int Containers()
        {
            return Object.FindObjectsOfType<Transform>(true).Count(transform => transform.name == ContainerName);
        }

        private static bool Near(Vector3 a, Vector3 b)
        {
            return Vector3.Distance(a, b) <= Tolerance;
        }

        private int Int(string name)
        {
            return (int)_probe.GetProgramVariable(name);
        }

        private bool Flag(string name)
        {
            return _probe.GetProgramVariable(name) is bool value && value;
        }

        private static IEnumerator WaitUntil(Func<bool> done, string message)
        {
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!done() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(done(), Is.True, message);
        }

        private static IEnumerator WaitFrames(int count)
        {
            int target = Time.frameCount + count;
            while (Time.frameCount < target)
            {
                yield return null;
            }
        }

        private static IEnumerator WaitSeconds(float seconds)
        {
            float end = Time.time + seconds;
            while (Time.time < end)
            {
                yield return null;
            }
        }

        private static readonly Type UdonInterface = typeof(UdonSharpEditorUtility).Assembly.GetType("UdonSharp.Compiler.Udon.CompilerUdonInterface", true);

        private static MemberInfo Method(Type type, string name, params Type[] parameters)
        {
            MethodInfo method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static, null, parameters, null);
            Assert.That(method, Is.Not.Null, $"{type.Name}.{name} がない（試験の書き誤り）");
            return method;
        }

        private static MemberInfo Getter(Type type, string name)
        {
            MethodInfo getter = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)?.GetGetMethod();
            Assert.That(getter, Is.Not.Null, $"{type.Name}.{name} の get がない（試験の書き誤り）");
            return getter;
        }

        private static MemberInfo Setter(Type type, string name)
        {
            MethodInfo setter = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetSetMethod();
            Assert.That(setter, Is.Not.Null, $"{type.Name}.{name} の set がない（試験の書き誤り）");
            return setter;
        }

        /// <summary>Class Exposure Tree と同じく、継承した型から宣言した型へさかのぼって公開を探す。</summary>
        private static bool Exposed(MemberInfo member)
        {
            var method = (MethodBase)member;
            Type declaring = method.DeclaringType;
            for (Type type = method.ReflectedType ?? declaring; type != null && (type == declaring || type.IsSubclassOf(declaring)); type = type.BaseType)
            {
                string signature = (string)Invoke("GetUdonMethodName", method, type);
                if ((bool)Invoke("IsExposedToUdon", signature))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsUdonEvent(string name)
        {
            return (bool)Invoke("IsUdonEventName", name);
        }

        private static object Invoke(string name, params object[] arguments)
        {
            MethodInfo method = UdonInterface.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(candidate => candidate.Name == name && candidate.GetParameters().Length == arguments.Length
                    && candidate.GetParameters().Zip(arguments, (parameter, argument) => argument == null || parameter.ParameterType.IsInstanceOfType(argument)).All(ok => ok));
            return method.Invoke(null, arguments);
        }

        private static void SaveVehicle(string path, Material material, AudioClip impactClip, AudioClip loopClip)
        {
            var root = new GameObject(VehicleName);
            try
            {
                var container = new GameObject(ContainerName);
                container.transform.SetParent(root.transform, false);
                container.transform.localPosition = ContainerLocal;
                var slots = new GameObject[SlotCount];
                var fine = new GameObject[SlotCount];
                for (int i = 0; i < SlotCount; i++)
                {
                    slots[i] = new GameObject("Slot" + i);
                    slots[i].transform.SetParent(container.transform, false);
                    AddAudio(slots[i], impactClip, false);
                    AddParticles(slots[i], "Core", CoreCount, false, material);
                    fine[i] = AddParticles(slots[i], FineName, FineCount, false, material);
                    slots[i].SetActive(false);
                }

                var loop = new GameObject(LoopName);
                loop.transform.SetParent(root.transform, false);
                AddAudio(loop, loopClip, true);
                AddParticles(loop, "Core", 0, true, material);
                loop.SetActive(false);

                var effects = new GameObject("Effects");
                effects.transform.SetParent(root.transform, false);
                YakimaTankCombatFxProbe probe = UdonSharpUndo.AddComponent<YakimaTankCombatFxProbe>(effects);
                probe.container = container.transform;
                probe.slots = slots;
                probe.fineParts = fine;
                probe.loopEffect = loop;
                probe.lodDistance = LodDistance;
                probe.impactNormal = Vector3.up;
                UdonSharpEditorUtility.CopyProxyToUdon(probe);
                UdonSharpEditorUtility.GetBackingUdonBehaviour(probe).SyncMethod = Networking.SyncType.None;
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>SPEC §1.6 のサンプルと同じ形：Play On Awake、World Simulation Space、Stop Action なし。ループでなければ時刻 0 の 1 回の放出。</summary>
        private static GameObject AddParticles(GameObject parent, string name, int burst, bool loop, Material material)
        {
            var node = new GameObject(name);
            node.transform.SetParent(parent.transform, false);
            ParticleSystem particles = node.AddComponent<ParticleSystem>();
            particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = particles.main;
            main.loop = loop;
            main.duration = loop ? 5f : 0.1f;
            main.startLifetime = loop ? 1f : ImpactLifetime;
            main.startSpeed = 0f;
            main.startSize = 0.1f;
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.playOnAwake = true;
            main.stopAction = ParticleSystemStopAction.None;
            main.maxParticles = 100;

            // 試験の場にはカメラがない。見えていないループを止める既定の間引きで、時間の判定が崩れないようにする。
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            ParticleSystem.EmissionModule emission = particles.emission;
            emission.rateOverTime = loop ? LoopRate : 0f;
            emission.SetBursts(burst > 0 ? new[] { new ParticleSystem.Burst(0f, (short)burst) } : new ParticleSystem.Burst[0]);
            ParticleSystem.ShapeModule shape = particles.shape;
            shape.enabled = false;

            ParticleSystemRenderer renderer = node.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Mesh;
            renderer.mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            renderer.enableGPUInstancing = true;
            renderer.sharedMaterial = material;
            return node;
        }

        private static void AddAudio(GameObject node, AudioClip clip, bool loop)
        {
            AudioSource audio = node.AddComponent<AudioSource>();
            audio.clip = clip;
            audio.playOnAwake = true;
            audio.loop = loop;
            audio.spatialBlend = 1f;
        }
    }
}
