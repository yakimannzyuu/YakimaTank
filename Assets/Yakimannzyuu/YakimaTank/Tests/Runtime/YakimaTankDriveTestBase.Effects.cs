using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;
using Effects = Yakimannzyuu.YakimaTank.YakimaTankVehicleEffects;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 生成した車両の走行の演出（基本演出 SPEC の FX-DRV-01・FX-WHL-01・FX-TRK-01・FX-TUN-01・FX-ENG-01・FX-LIF-01・FX-OPT-01）。生成が配線した演出の Udon を、Udon VM の上で動かす。
    /// 履帯は、生成が結線した表示用 Animator の出力を、Renderer のシェイプキーの実際の重みで読む（Udon の位相の値だけでは、Animator が評価した証拠にならない）。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private static AudioClip _silentEngineClip;

        private UdonBehaviour EffectsUdon => Part(typeof(Effects));

        /// <summary>
        /// 生成が置いたエンジンの音源。生成の設定にクリップがなければ、無音のクリップを入れる。
        /// 製品のテスト用の設定は演出の素材を空にして、素材なしでも走行と戦闘が通ることを見ているため（FX-OPT-01）。音源の置き方と配線は生成のものを使う。
        /// </summary>
        private AudioSource EngineSource()
        {
            var source = Read<AudioSource>(EffectsUdon, nameof(Effects.engineSource));
            Assert.That(source != null, Is.True, "生成がエンジンの音源を渡していない");
            if (source.clip == null)
            {
                if (_silentEngineClip == null)
                {
                    _silentEngineClip = AudioClip.Create("SilentEngine", 4410, 1, 44100, false);
                }

                source.clip = _silentEngineClip;
            }

            return source;
        }

        private float LeftPhase => Read<float>(EffectsUdon, nameof(Effects.leftTrackPhase));

        private float RightPhase => Read<float>(EffectsUdon, nameof(Effects.rightTrackPhase));

        private Transform[] ShownWheels()
        {
            UdonBehaviour effects = EffectsUdon;
            return Read<Transform[]>(effects, nameof(Effects.leftRoadWheels)).Concat(Read<Transform[]>(effects, nameof(Effects.rightRoadWheels))).ToArray();
        }

        private static float LargestTurn(Transform[] wheels, Quaternion[] from)
        {
            return wheels.Select((wheel, index) => Quaternion.Angle(wheel.localRotation, from[index])).Max();
        }

        /// <summary>左右の履帯の速さが 0（止まっているとみなす）になるまで待つ。</summary>
        private IEnumerator WaitDisplayStopped()
        {
            UdonBehaviour effects = EffectsUdon;
            float deadline = Time.realtimeSinceStartup + 5f;
            while ((Read<float>(effects, nameof(Effects.leftSpeed)) != 0f || Read<float>(effects, nameof(Effects.rightSpeed)) != 0f) &&
                   Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Read<float>(effects, nameof(Effects.leftSpeed)), Is.EqualTo(0f), "止まらない（判定にならない）");
            Assert.That(Read<float>(effects, nameof(Effects.rightSpeed)), Is.EqualTo(0f), "止まらない（判定にならない）");
        }

        [UnityTest]
        public IEnumerator 表示と音を止めても走行と同期は進む()
        {
            yield return Place();
            UdonBehaviour effects = EffectsUdon;
            effects.gameObject.SetActive(false);
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(2f);

            Assert.That(Vector3.Dot(_vehicleRoot.transform.position - start, forward),
                Is.GreaterThanOrEqualTo(0.5f), "表示を止めると走行が止まる");
            UdonBehaviour sync = Part(typeof(YakimaTankVehicleSync));
            sync.OnPreSerialization();
            Assert.That(Vector3.Distance(Read<Vector3>(sync, nameof(YakimaTankVehicleSync.syncPosition)), Body.position),
                Is.LessThan(0.01f), "表示を止めると同期の送信値が進まない");
            effects.gameObject.SetActive(true);
        }

        [UnityTest]
        public IEnumerator 所有側の表示転輪は物理輪の中心に追従して上下の差がストローク内に収まる()
        {
            yield return Place();
            UdonBehaviour effects = EffectsUdon;
            yield return PhysicsSeconds(1f);

            // W0/W1: 生成が結線した物理輪を Udon VM から読み、差が有限でストローク内にあること。
            Assert.That(Read<int>(effects, nameof(Effects.roadWheelReads)), Is.GreaterThan(0),
                "物理輪の中心を読んでいない（GetWorldPose が使えない可能性）");
            float suspension = Read<float>(effects, nameof(Effects.suspensionDistance));
            Assert.That(suspension, Is.GreaterThan(0f), "生成がサスペンションの長さを渡していない");
            float rest = Effects.RestExtension(suspension, Read<float>(effects, nameof(Effects.suspensionTargetPosition)));
            foreach (float offset in Read<float[]>(effects, nameof(Effects.leftRoadWheelOffsets))
                         .Concat(Read<float[]>(effects, nameof(Effects.rightRoadWheelOffsets))))
            {
                Assert.That(float.IsNaN(offset) || float.IsInfinity(offset), Is.False, "差が有限でない");
                Assert.That(offset, Is.InRange(rest - suspension - 1e-3f, rest + 1e-3f), "差がストロークの外");
            }

            foreach (Transform wheel in ShownWheels())
            {
                Assert.That(float.IsNaN(wheel.localPosition.y), Is.False, "表示転輪の位置が有限でない");
            }
        }

        private static bool IsHitbox(Collider collider)
        {
            return collider.GetComponents<UdonBehaviour>().Any(b => UdonSharpEditor.UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox));
        }

        /// <summary>
        /// 表示転輪を、演出が動かす量よりずっと大きく動かして見る。演出の Udon は、動かした輪を書き直さないように止めておく。
        /// </summary>
        [UnityTest]
        public IEnumerator 表示転輪を大きく動かしてもゲーム用の部品と物理の形と命中の当たりと車体の姿勢は変わらない()
        {
            yield return Place();
            yield return PhysicsSeconds(2f);
            UdonBehaviour effects = EffectsUdon;
            effects.gameObject.SetActive(false);
            Transform root = _vehicleRoot.transform;
            Transform[] wheels = ShownWheels()
                .Concat(Read<Transform[]>(effects, nameof(Effects.leftExtraWheels)))
                .Concat(Read<Transform[]>(effects, nameof(Effects.rightExtraWheels)))
                .Where(wheel => wheel != null).ToArray();
            Assert.That(wheels, Is.Not.Empty, "表示転輪がない（判定にならない）");

            // 砲弾が当たる物（トリガーでないコライダーと、命中の判定）。オーナーの画面では物理の形も有効。
            Collider[] colliders = _vehicleRoot.GetComponentsInChildren<Collider>()
                .Where(collider => collider.enabled && (!collider.isTrigger || IsHitbox(collider))).ToArray();
            Assert.That(colliders.Count(IsHitbox), Is.EqualTo(2), "命中の判定が 2 つない（判定にならない）");
            Assert.That(colliders.Count(collider => collider is WheelCollider), Is.GreaterThan(0), "物理の輪がない（判定にならない）");
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            Transform[] parts = new[] { nameof(YakimaTankWeaponSync.turret), nameof(YakimaTankWeaponSync.barrel), nameof(YakimaTankWeaponSync.muzzle) }
                .Select(name => Read<Transform>(WeaponUdon, name))
                .Concat(new[] { seat.transform, Read<Transform>(seat, nameof(YakimaTankSeat.seatAnchor)) })
                .Concat(colliders.Select(collider => collider.transform)).ToArray();
            foreach (Transform wheel in wheels)
            {
                Assert.That(parts.Where(part => part.IsChildOf(wheel)), Is.Empty, wheel.name + " の下にゲーム用の部品がある");
            }

            Vector3[] starts = wheels.Select(wheel => wheel.position).ToArray();
            Vector3 Offset(Vector3 start) => root.right * (root.InverseTransformPoint(start).x < 0f ? -3f : 3f) + root.up;

            void MoveWheels(float turn)
            {
                for (int index = 0; index < wheels.Length; index++)
                {
                    wheels[index].SetPositionAndRotation(starts[index] + Offset(starts[index]), Quaternion.Euler(turn, 2f * turn, 0f));
                }

                Physics.SyncTransforms();
            }

            // 元の輪の所と、動かした先の両方を、砲弾と同じくトリガーも含めて横から撃ち抜く。
            string[] Hits()
            {
                return starts.Concat(starts.Select(start => start + Offset(start)))
                    .SelectMany((point, ray) => Physics.RaycastAll(point - root.right * 20f, root.right, 40f, ~0, QueryTriggerInteraction.Collide)
                        .Where(hit => colliders.Contains(hit.collider) || wheels.Any(wheel => hit.collider.transform.IsChildOf(wheel) && !hit.collider.isTrigger))
                        .Select(hit => $"{ray}:{hit.collider.GetInstanceID()}:{hit.distance:F3}").OrderBy(text => text)).ToArray();
            }

            Physics.SyncTransforms();
            Vector3[] positions = parts.Select(part => part.position).ToArray();
            Quaternion[] rotations = parts.Select(part => part.rotation).ToArray();
            Bounds[] shapes = colliders.Select(collider => collider.bounds).ToArray();
            string[] hits = Hits();
            Assert.That(hits, Is.Not.Empty, "車両に当たらない（判定にならない）");
            Vector3 center = Body.centerOfMass;
            Vector3 inertia = Body.inertiaTensor;

            MoveWheels(70f);
            Assert.That(parts.Select(part => part.position), Is.EqualTo(positions), "部品の位置");
            Assert.That(parts.Select(part => part.rotation), Is.EqualTo(rotations), "部品の向き");
            Assert.That(colliders.Select(collider => collider.bounds), Is.EqualTo(shapes), "コライダーの範囲");
            Assert.That(Hits(), Is.EqualTo(hits), "当たる物と距離");

            // 動かし続けても、止まった車体は動かない。
            Vector3 bodyPosition = Body.position;
            Quaternion bodyRotation = Body.rotation;
            double begin = Time.fixedTimeAsDouble;
            while (!Elapsed(begin, 1f))
            {
                MoveWheels((float)(Time.fixedTimeAsDouble - begin) * 720f);
                yield return new WaitForFixedUpdate();
            }

            Assert.That(Vector3.Distance(Body.position, bodyPosition), Is.LessThan(0.01f), "車体の位置");
            Assert.That(Quaternion.Angle(Body.rotation, bodyRotation), Is.LessThan(0.1f), "車体の向き");
            Assert.That(Body.centerOfMass, Is.EqualTo(center), "重心");
            Assert.That(Body.inertiaTensor, Is.EqualTo(inertia), "慣性");
        }

        /// <summary>生成の検証では止まる指定を、生成の後に差し替えた形で作る。準備は最初の 1 回だけなので、済んだ印を戻してやり直させる。</summary>
        [UnityTest]
        public IEnumerator 表示転輪が砲塔を指していたらその輪だけを外して砲塔を回さず走行とほかの輪は動く()
        {
            yield return Place();
            UdonBehaviour effects = EffectsUdon;
            Transform turret = Read<Transform>(WeaponUdon, nameof(YakimaTankWeaponSync.turret));
            Quaternion facing = turret.localRotation;
            Vector3 place = turret.localPosition;
            Assert.That(effects.GetProgramVariableType("_prepared"), Is.EqualTo(typeof(bool)), "準備の印の変数がない");
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ゲーム用の階層"));
            effects.SetProgramVariable("_prepared", false);
            effects.SetProgramVariable(nameof(Effects.leftExtraWheels), new[] { turret });
            effects.SetProgramVariable(nameof(Effects.leftExtraWheelRadii), new[] { 0.3f });
            yield return null;
            yield return null;
            Assert.That(Read<Transform[]>(effects, nameof(Effects.leftExtraWheels))[0] == null, Is.True, "砲塔を外さない");

            Transform[] wheels = ShownWheels();
            Assert.That(wheels.All(wheel => wheel != null), Is.True, "正しい輪まで外した");
            Quaternion[] from = wheels.Select(wheel => wheel.localRotation).ToArray();
            Vector3 start = _vehicleRoot.transform.position;
            SetInput(1f, 0f, 0f);
            float turned = 0f;
            double begin = Time.fixedTimeAsDouble;
            while (!Elapsed(begin, 1f))
            {
                yield return null;
                turned = Mathf.Max(turned, LargestTurn(wheels, from));
                Assert.That(Quaternion.Angle(turret.localRotation, facing), Is.LessThan(0.01f), "砲塔が回った");
                Assert.That(Vector3.Distance(turret.localPosition, place), Is.LessThan(1e-4f), "砲塔が動いた");
            }

            Assert.That(turned, Is.GreaterThan(1f), "ほかの輪が回らない");
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, start), Is.GreaterThan(0.1f), "走らない");
        }

        [UnityTest]
        public IEnumerator 運転手が乗ると車両の音源のうちエンジンの1本だけが車体の中でアイドルの高さと大きさで鳴る()
        {
            yield return Place(withPlayer: true);
            AudioSource engine = EngineSource();
            yield return null;
            Assert.That(engine.isPlaying, Is.False, "運転手がいないのに鳴っている");

            yield return Board();
            yield return null;

            Assert.That(_vehicleRoot.GetComponentsInChildren<AudioSource>(true).Where(source => source.isPlaying), Is.EqualTo(new[] { engine }), "鳴っている音源はエンジンの 1 本だけ");
            Assert.That(engine.transform.IsChildOf(_vehicleRoot.transform), Is.True, "音源が車体に付いて行かない");
            Assert.That(engine.loop, Is.True);
            Assert.That(engine.spatialBlend, Is.EqualTo(1f), "3D");
            Assert.That(engine.pitch, Is.EqualTo(_settings.engineIdlePitch).Within(0.02f), "止まっていればアイドルの高さ");
            Assert.That(engine.volume, Is.EqualTo(_settings.engineIdleVolume).Within(0.02f), "止まっていればアイドルの大きさ");
        }

        [UnityTest]
        public IEnumerator 乗って超信地旋回するとエンジンの音の高さと大きさがアイドルより上がり止まるとアイドルに戻る()
        {
            yield return Place(withPlayer: true);
            AudioSource engine = EngineSource();
            yield return Board();
            StopAdapters();
            SetControl(0f, YakimaTankControlState.GearForward, 1f, 0f);
            yield return PhysicsSeconds(2f);

            UdonBehaviour effects = EffectsUdon;
            Assert.That(Vector3.Dot(Body.angularVelocity, _vehicleRoot.transform.up), Is.GreaterThan(0.05f), "右へ回っていない（判定にならない）");
            float load = Read<float>(effects, nameof(Effects.engineLoad));
            Assert.That(load, Is.GreaterThan(0.01f), "超信地旋回でも負荷が上がる");
            Assert.That(engine.isPlaying, Is.True);
            Assert.That(engine.pitch, Is.GreaterThan(_settings.engineIdlePitch + 0.001f), "高さが上がる");
            Assert.That(engine.volume, Is.GreaterThan(_settings.engineIdleVolume + 0.001f), "大きさが上がる");
            Assert.That(engine.pitch, Is.EqualTo(Mathf.Lerp(_settings.engineIdlePitch, _settings.engineFullPitch, load)).Within(1e-4f), "高さは負荷で線形に補間");
            Assert.That(engine.volume, Is.EqualTo(Mathf.Lerp(_settings.engineIdleVolume, _settings.engineFullVolume, load)).Within(1e-4f), "大きさは負荷で線形に補間");

            SetControl(0f, YakimaTankControlState.GearForward, 0f, 1f);
            yield return WaitDisplayStopped();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Read<float>(effects, nameof(Effects.engineLoad)) > 1e-3f && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(engine.isPlaying, Is.True, "止まっても運転手がいれば鳴らす");
            Assert.That(engine.pitch, Is.EqualTo(_settings.engineIdlePitch).Within(1e-3f), "止まるとアイドルの高さ");
            Assert.That(engine.volume, Is.EqualTo(_settings.engineIdleVolume).Within(1e-3f), "止まるとアイドルの大きさ");
        }

        [UnityTest]
        public IEnumerator 運転手が降りると音の高さを保ったまま音量を下げて止め乗り直すとアイドルから鳴らす()
        {
            yield return Place(withPlayer: true);
            AudioSource engine = EngineSource();
            yield return Board();
            StopAdapters();
            SetControl(0f, YakimaTankControlState.GearForward, 1f, 0f);
            yield return PhysicsSeconds(1f);
            Assert.That(engine.pitch, Is.GreaterThan(_settings.engineIdlePitch + 0.001f), "高さが上がっていない（保つかの判定にならない）");

            yield return Exit();
            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False, "降りていない（判定にならない）");
            float deadline = Time.realtimeSinceStartup + 3f;
            while (CallReturning<bool>(SyncUdon, nameof(YakimaTankVehicleSync._HasDriver)) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(CallReturning<bool>(SyncUdon, nameof(YakimaTankVehicleSync._HasDriver)), Is.False, "運転手が残っている（判定にならない）");

            // 運転手のいないフレームを 1 回処理させる。ここから音量を下げている。
            yield return null;
            Assert.That(engine.isPlaying, Is.True, "降りてすぐには止めない（音量を下げる）");
            Assert.That(engine.volume, Is.GreaterThanOrEqualTo(Effects.EngineStopVolume));
            float pitch = engine.pitch;
            float last = engine.volume;
            while (engine.isPlaying && Time.realtimeSinceStartup < deadline)
            {
                Assert.That(engine.pitch, Is.EqualTo(pitch).Within(1e-5f), "下げている間は高さを保つ");
                Assert.That(engine.volume, Is.LessThanOrEqualTo(last), "音量は下がり続ける");
                last = engine.volume;
                yield return null;
            }

            Assert.That(engine.isPlaying, Is.False, "音量を下げた後に止まらない");
            Assert.That(Flag(EffectsUdon, nameof(Effects.engineRunning)), Is.False);

            yield return WaitDisplayStopped();
            yield return Board();
            yield return null;
            Assert.That(engine.isPlaying, Is.True, "乗り直すと鳴らす");
            Assert.That(engine.pitch, Is.EqualTo(_settings.engineIdlePitch).Within(1e-4f), "乗り直すとアイドルの高さから");
            Assert.That(engine.volume, Is.EqualTo(_settings.engineIdleVolume).Within(1e-4f), "乗り直すとアイドルの大きさから");
        }

        [UnityTest]
        public IEnumerator 破壊されると運転手が乗ったままでもすぐにエンジンの音を止め押されても輪と履帯の位相を止める()
        {
            yield return Place(withPlayer: true);
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 100f));
            yield return PhysicsSeconds(0.5f);
            AudioSource engine = EngineSource();
            yield return Board();
            StopAdapters();
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(1.5f);
            Assert.That(engine.isPlaying, Is.True, "鳴っていない（判定にならない）");
            Assert.That(ForwardSpeed, Is.GreaterThan(0.5f), "走っていない（判定にならない）");

            // 座席への知らせを通さずに HP だけを 0 にする。運転手が乗ったままでも、降りたからではなく破壊で止まることを見る。
            LifeUdon.SetProgramVariable(nameof(Life.health), 0);
            yield return null;

            Assert.That(CallReturning<bool>(SyncUdon, nameof(YakimaTankVehicleSync._HasDriver)), Is.True, "運転手がいない（判定にならない）");
            Assert.That(engine.isPlaying, Is.False, "破壊されたら音量を下げずに次のフレームで止める");
            Assert.That(Flag(EffectsUdon, nameof(Effects.lifeDestroyed)), Is.True);
            Transform[] wheels = ShownWheels();
            Quaternion[] frozen = wheels.Select(wheel => wheel.localRotation).ToArray();
            float left = LeftPhase;
            float right = RightPhase;

            double start = Time.fixedTimeAsDouble;
            while (!Elapsed(start, 0.5f))
            {
                Body.velocity = _vehicleRoot.transform.forward * 3f;
                yield return new WaitForFixedUpdate();
            }

            yield return null;
            Assert.That(DisplayVelocity.magnitude, Is.GreaterThan(0.5f), "押されていない（判定にならない）");
            Assert.That(LeftPhase, Is.EqualTo(left), "左の位相を止める");
            Assert.That(RightPhase, Is.EqualTo(right), "右の位相を止める");
            Assert.That(LargestTurn(wheels, frozen), Is.LessThan(0.01f), "輪を止める");
            Assert.That(engine.isPlaying, Is.False, "破壊の間は鳴らさない");
        }

        [UnityTest]
        public IEnumerator 同じ世代のまま被弾してHPが変わっても通知の入口から読み直しても走行表示を初期化しない()
        {
            yield return PlaceWithShooter();
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(1f);
            SetInput(0f, 0f, 1f);
            yield return WaitDisplayStopped();
            UdonBehaviour effects = EffectsUdon;
            int generation = Read<int>(effects, nameof(Effects.lifeGeneration));

            // 位相を 0 から離しておく。初期化すると 0 になるので、止めた後に車体がわずかに動いた分（0.01 未満）と見分けられる。
            effects.SetProgramVariable(nameof(Effects.leftTrackPhase), 0.5f);
            effects.SetProgramVariable(nameof(Effects.rightTrackPhase), 0.5f);
            InjectHit(LifeUdon, LocalId, ShooterIndex, 1, RespawnGeneration);
            Assert.That(Health, Is.EqualTo(75), "被弾していない（判定にならない）");
            for (int frame = 0; frame < 3; frame++)
            {
                yield return null;
            }

            Assert.That(RespawnGeneration, Is.EqualTo(generation), "世代が変わった（判定にならない）");
            Assert.That(Read<int>(effects, nameof(Effects.lifeGeneration)), Is.EqualTo(generation));
            Assert.That(LeftPhase, Is.EqualTo(0.5f).Within(0.01f), "毎フレームの監視で左の位相を 0 に戻さない");
            Assert.That(RightPhase, Is.EqualTo(0.5f).Within(0.01f), "毎フレームの監視で右の位相を 0 に戻さない");

            // 通知の入口（#15 が呼ぶ）から読み直す。呼ぶ前と後のあいだに Update はないので、表示は 1 つも変わらない。
            Transform[] wheels = ShownWheels();
            Quaternion[] before = wheels.Select(wheel => wheel.localRotation).ToArray();
            float left = LeftPhase;
            float right = RightPhase;
            effects.SendCustomEvent(nameof(Effects._ApplyLife));
            effects.SendCustomEvent(nameof(Effects._ApplyLife));

            Assert.That(LeftPhase, Is.EqualTo(left), "通知の入口から読み直しても左の位相を戻さない");
            Assert.That(RightPhase, Is.EqualTo(right), "通知の入口から読み直しても右の位相を戻さない");
            Assert.That(LargestTurn(wheels, before), Is.LessThan(1e-3f), "通知の入口から読み直しても輪を初期の向きに戻さない");
            Assert.That(Read<int>(effects, nameof(Effects.lifeGeneration)), Is.EqualTo(generation));
        }

        [UnityTest]
        public IEnumerator 復活すると新しい世代で走行表示を1回だけ初期化し直後の位相は0で輪は初期の向きに戻る()
        {
            yield return PlaceWithShooter();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 0.5f));

            // 初期の向きは、再適用で戻した後の向きで比べる。置いてから落ち着くまでに輪が回っていても、判定がずれない。
            UdonBehaviour effects = EffectsUdon;
            Transform[] wheels = ShownWheels();
            Quaternion[] initial = wheels.Select(wheel => wheel.localRotation).ToArray();
            yield return WaitReady(_vehicle);
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(1f);
            Assert.That(LeftPhase, Is.Not.EqualTo(0f), "位相が進んでいない（判定にならない）");
            Assert.That(LargestTurn(wheels, initial), Is.GreaterThan(1f), "輪が回っていない（判定にならない）");
            int generation = Read<int>(effects, nameof(Effects.lifeGeneration));
            int resets = Read<int>(effects, nameof(Effects.driveResets));

            DestroyByHits(1);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Read<int>(effects, nameof(Effects.lifeGeneration)) == generation && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            // 新しい世代を読んだフレーム。初期化の後、そのフレームでは距離を加えない（復活で最初の位置へ戻った分も積まない）。
            Assert.That(Read<int>(effects, nameof(Effects.lifeGeneration)), Is.EqualTo(generation + 1), "復活しない");
            Assert.That(RespawnGeneration, Is.EqualTo(generation + 1));
            Assert.That(LeftPhase, Is.EqualTo(0f), "復活の直後の左の位相");
            Assert.That(RightPhase, Is.EqualTo(0f), "復活の直後の右の位相");
            Assert.That(LargestTurn(wheels, initial), Is.LessThan(0.01f), "輪を初期の向きに戻す");
            Assert.That(Flag(effects, nameof(Effects.lifeDestroyed)), Is.False);

            // 生存の状態の通知（#15）と毎フレームの監視の両方が新しい世代を読んでも、初期化は 1 回。
            Assert.That(Read<int>(effects, nameof(Effects.driveResets)), Is.EqualTo(resets + 1), "復活で走行表示を 2 回以上初期化した");

            // 同じ世代のまま走らせても、もう一度は初期化しない。
            yield return WaitReady(_vehicle);
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(1f);
            Assert.That(Read<int>(effects, nameof(Effects.lifeGeneration)), Is.EqualTo(generation + 1));
            Assert.That(Read<int>(effects, nameof(Effects.driveResets)), Is.EqualTo(resets + 1), "復活の後の同じ世代で走行表示をもう一度初期化した");
            Assert.That(LeftPhase, Is.Not.EqualTo(0f), "復活の後に位相が進まない");
            Assert.That(LargestTurn(wheels, initial), Is.GreaterThan(1f), "復活の後に輪が回らない");
        }

        [UnityTest]
        public IEnumerator Play中の再適用でエンジンの新しい数値が効き鳴っている音を止めずにアイドルから続ける()
        {
            yield return Place(withPlayer: true);
            AudioSource engine = EngineSource();
            yield return Board();
            StopAdapters();
            yield return null;
            Assert.That(engine.isPlaying, Is.True, "鳴っていない（判定にならない）");
            Assert.That(_settings.engineIdlePitch, Is.Not.EqualTo(0.6f), "生成の値が再適用の値と同じ（判定にならない）");

            YakimaTankPlayTuning.Reapply(_vehicle, Working(w =>
            {
                w.engineIdlePitch = 0.6f;
                w.engineFullPitch = 1.7f;
                w.engineIdleVolume = 0.35f;
                w.engineFullVolume = 0.95f;
                w.engineFullLoadSpeed = 0.5f;
                w.engineResponseSeconds = 0f;
            }));
            Assert.That(Read<float>(EffectsUdon, nameof(Effects.engineLoad)), Is.EqualTo(0f), "再適用で負荷をアイドルに戻す");
            yield return null;

            Assert.That(engine.isPlaying, Is.True, "再適用で止めない");
            Assert.That(engine.pitch, Is.EqualTo(0.6f).Within(0.02f), "新しいアイドルの高さ");
            Assert.That(engine.volume, Is.EqualTo(0.35f).Within(0.02f), "新しいアイドルの大きさ");

            // 全負荷の速さ 0.5 m/s と時定数 0 が効けば、0.5 m/s を超えたフレームで新しい最大の高さと大きさになる。
            yield return WaitReady(_vehicle);
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (engine.pitch < 1.7f - 1e-3f && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(engine.pitch, Is.EqualTo(1.7f).Within(1e-3f), "新しい最大の高さ");
            Assert.That(engine.volume, Is.EqualTo(0.95f).Within(1e-3f), "新しい最大の大きさ");
        }

        [UnityTest]
        public IEnumerator 生成した走行の演出のUdonは右へ超信地旋回すると左の履帯を前へ進め右の履帯より速くする()
        {
            yield return Place();
            UdonBehaviour effects = Part(typeof(Effects));
            Assert.That(Read<float>(effects, nameof(Effects.halfTrackWidth)), Is.GreaterThan(0f), "生成が左右の履帯の中心の間隔の半分を渡していない");

            SetInput(0f, 1f, 0f);
            yield return PhysicsSeconds(2f);
            float yaw = Vector3.Dot(Body.angularVelocity, _vehicleRoot.transform.up);
            Assert.That(yaw, Is.GreaterThan(0.05f), "右へ回っていない（判定にならない）");

            // 左右の差は 2ωb。生成が b を渡していなければ、差がなくなる。
            float left = Read<float>(effects, nameof(Effects.leftSpeed));
            float right = Read<float>(effects, nameof(Effects.rightSpeed));
            Assert.That(left, Is.GreaterThan(0f), "左は前");
            Assert.That(right, Is.LessThan(left), "右旋回では右が左より遅い");
        }

        /// <summary>
        /// 再適用を通さず、生成で入った値だけで回ることを確かめる。再適用で輪を回すにする試験だけでは、
        /// 設定で輪を回すにしていない生成物（輪が回らない）を見逃すため。
        /// </summary>
        [UnityTest]
        public IEnumerator 輪を回す設定で生成した車両は再適用せずに前進すると左右の転輪がすべて回る()
        {
            yield return Place();
            UdonBehaviour effects = Part(typeof(Effects));
            Assert.That(Read<bool>(effects, nameof(Effects.animateRoadWheels)), Is.True, "生成の設定で輪を回すにしていない（判定にならない）");
            Transform[] left = Read<Transform[]>(effects, nameof(Effects.leftRoadWheels));
            Transform[] right = Read<Transform[]>(effects, nameof(Effects.rightRoadWheels));
            Assert.That(left, Is.Not.Empty, "生成が左の転輪を渡していない");
            Assert.That(right, Is.Not.Empty, "生成が右の転輪を渡していない");
            Transform[] wheels = left.Concat(right).ToArray();
            Assert.That(wheels, Has.None.Null, "転輪の参照が空");
            Quaternion[] initial = wheels.Select(wheel => wheel.localRotation).ToArray();

            // 一度でも 1 度以上回ったかを数える。最後の向きだけで比べると、ちょうど 1 周したときに回っていないと読むため。
            var turned = new bool[wheels.Length];
            SetInput(1f, 0f, 0f);
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!turned.All(value => value) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                for (int index = 0; index < wheels.Length; index++)
                {
                    turned[index] |= Quaternion.Angle(wheels[index].localRotation, initial[index]) >= 1f;
                }
            }

            Assert.That(wheels.Where((wheel, index) => !turned[index]).Select(wheel => wheel.name), Is.Empty, "回らない転輪");
        }

        [UnityTest]
        public IEnumerator Play中の再適用で演出の数値が演出のUdonに入り輪を初期の向きに位相を0に戻す()
        {
            yield return Place();
            UdonBehaviour effects = Part(typeof(Effects));
            Transform wheel = Read<Transform[]>(effects, nameof(Effects.leftRoadWheels))[0];
            YakimaTankSetupSettingsV0_8 working = Working(w =>
            {
                w.animateRoadWheels = true;
                w.leftWheelAxis = new Vector3(0f, 1f, 0f);
                w.rightWheelAxis = new Vector3(0f, 1f, 0f);
                w.invertLeftWheels = true;
                w.invertRightWheels = true;
                w.engineFullLoadSpeed = 5f;
                w.engineIdlePitch = 0.7f;
                w.engineFullPitch = 1.6f;
                w.engineIdleVolume = 0.3f;
                w.engineFullVolume = 0.9f;
                w.engineResponseSeconds = 0.4f;
                w.leftTrackCycleMeters = 1.5f;
                w.rightTrackCycleMeters = 2.5f;
            });

            YakimaTankPlayTuning.Reapply(_vehicle, working);
            foreach (string name in YakimaTankRuntimeValues.EffectsNames)
            {
                Assert.That(effects.GetProgramVariable(name), Is.EqualTo(YakimaTankRuntimeValues.SettingsField(name).GetValue(working)), name);
            }

            // 初期の向きは、再適用で戻した後の向きで比べる。置いてから落ち着くまでに輪が回っていても、判定がずれない。
            Quaternion initial = wheel.localRotation;
            Assert.That(Read<float>(effects, nameof(Effects.leftTrackPhase)), Is.EqualTo(0f), "再適用で位相を 0 に戻す");

            // 再適用で車両は最初の位置に戻って止まるので、もう一度走らせて輪を回し、位相を進める。
            yield return WaitReady(_vehicle);
            SetInput(1f, 0f, 0f);
            float deadline = Time.realtimeSinceStartup + 10f;
            while (Quaternion.Angle(wheel.localRotation, initial) < 1f && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Quaternion.Angle(wheel.localRotation, initial), Is.GreaterThanOrEqualTo(1f), "輪が回らない（判定にならない）");
            Assert.That(Read<float>(effects, nameof(Effects.leftTrackPhase)), Is.Not.EqualTo(0f), "位相が進まない（判定にならない）");

            YakimaTankPlayTuning.Reapply(_vehicle, working);

            Assert.That(Quaternion.Angle(wheel.localRotation, initial), Is.LessThan(0.01f), "輪を初期の向きに戻す");
            Assert.That(Read<float>(effects, nameof(Effects.leftTrackPhase)), Is.EqualTo(0f), "左の位相を 0 に戻す");
            Assert.That(Read<float>(effects, nameof(Effects.rightTrackPhase)), Is.EqualTo(0f), "右の位相を 0 に戻す");
        }

        // ---- 履帯の表示（基本演出 SPEC の FX-TRK-01・FX-OPT-01、#14 T7） ----

        private const string TrackWorkspaceName = "PlayModeTracks";

        /// <summary>履帯の試験の車両の左右の周期（m）。左右で変え、各側の位相がその側の周期で進むことを見分ける。</summary>
        private const float LeftTrackCycle = 1f;
        private const float RightTrackCycle = 1.5f;

        /// <summary>重みの許容（T1 と同じ）と、1 フレームの位相の進みの許容。</summary>
        private const float TrackWeightTolerance = 0.5f;
        private const float TrackPhaseTolerance = 1e-4f;

        /// <summary>派生のクラスごとに Setup が呼ばれても、同じ実行の中では 1 回だけ生成する。</summary>
        private static bool _trackVehiclesGenerated;

        /// <summary>
        /// 履帯の試験の車両を、Play に入る前に生成する（Play 中に U# の Prefab を作ると Udon に値が入らない）。
        /// 左右の履帯にシェイプキーを持つテスト用のモデルから、左右のクリップを結線した車両と、右のクリップだけがない車両の 2 台を作る。
        /// 製品の試験の車両（<see cref="LoadSettings"/>）は演出の素材を空のまま（FX-OPT-01）にしておくため、別に作る。
        /// 開発側の参考モデルにはまだ履帯のクリップがない（T8 で入れる）ので、どの派生のクラスもこの 2 台で流す。
        /// </summary>
        private static void GenerateTrackVehicles()
        {
            if (_trackVehiclesGenerated)
            {
                return;
            }

            var workspace = new TestWorkspace(TrackWorkspaceName);
            GameObject model = workspace.CreateTrackModel();
            AnimationClip left = workspace.CreateTrackClip("LeftTrackClip", 1f,
                TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape));

            // 右は左の 2 倍の長さにする。位相が秒ではなく正規化した時間として入ることも見る（T1 と同じ）。
            AnimationClip right = workspace.CreateTrackClip("RightTrackClip", 2f,
                TestWorkspace.TrackShape(TestWorkspace.GeneratedRightTrackPath, TestWorkspace.RightTrackShape));
            foreach (bool leftOnly in new[] { false, true })
            {
                YakimaTankSetupSettingsV0_8 settings = workspace.CreateSettings(model, leftOnly ? "LeftOnlySettings" : "TracksSettings");
                settings.outputPrefabPath = workspace.Folder + (leftOnly ? "/Generated/LeftOnly.prefab" : "/Generated/Tracks.prefab");
                settings.leftTrackClip = left;
                settings.rightTrackClip = leftOnly ? null : right;
                settings.leftTrackCycleMeters = LeftTrackCycle;
                settings.rightTrackCycleMeters = RightTrackCycle;
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssetIfDirty(settings);
                SetupResult result = YakimaTankSetupService.Generate(settings);
                if (!result.Succeeded)
                {
                    throw new System.InvalidOperationException("履帯の試験の車両を生成できません: " + result.Error);
                }

                SetupDiagnostic unusable = result.Diagnostics.FirstOrDefault(d =>
                    d.Field == nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) || d.Field == nameof(YakimaTankSetupSettingsV0_8.rightTrackClip));
                if (unusable != null)
                {
                    throw new System.InvalidOperationException("履帯の試験の車両のクリップを使えません: " + unusable.Message);
                }
            }

            _trackVehiclesGenerated = true;
        }

        private static void DisposeTrackVehicles()
        {
            new TestWorkspace(TrackWorkspaceName).Dispose();
            _trackVehiclesGenerated = false;
        }

        /// <summary>履帯の試験の車両の設定。leftOnly なら、右のクリップがない車両。</summary>
        private static YakimaTankSetupSettingsV0_8 TrackSettings(bool leftOnly)
        {
            string path = new TestWorkspace(TrackWorkspaceName).Folder + (leftOnly ? "/LeftOnlySettings.asset" : "/TracksSettings.asset");
            var settings = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path);
            Assert.That(settings, Is.Not.Null, "履帯の試験の車両の設定がない（Setup で生成していない）: " + path);
            return settings;
        }

        /// <summary>1 フレームの終わりの、左右の履帯の速さ・位相と Renderer の重み、そのフレームで演出の Udon が進めた秒数。</summary>
        private struct TrackFrame
        {
            public float LeftSpeed;
            public float RightSpeed;
            public float LeftPhase;
            public float RightPhase;
            public float LeftWeight;
            public float RightWeight;
            public float Seconds;

            public override string ToString()
            {
                return $"左の位相 {LeftPhase:F4}・重み {LeftWeight:F2}・速さ {LeftSpeed:F3}、右の位相 {RightPhase:F4}・重み {RightWeight:F2}・速さ {RightSpeed:F3}";
            }
        }

        /// <summary>位相 phase のときに、テストのクリップが入れる重み（位相 0 で 10、1 で 90）。</summary>
        private static float TrackWeight(float phase)
        {
            return TestWorkspace.TrackBaseWeight + TestWorkspace.TrackSpanWeight * phase;
        }

        /// <summary>位相の差を −0.5〜0.5 に折り返す（位相 0 と 1 は同じ姿勢）。</summary>
        private static float PhaseDifference(float from, float to)
        {
            float difference = to - from;
            return difference - Mathf.Round(difference);
        }

        private SkinnedMeshRenderer TrackRenderer(string path)
        {
            Transform found = _vehicleRoot.transform.Find(path);
            Assert.That(found, Is.Not.Null, "置いた車両に " + path + " がない");
            return found.GetComponent<SkinnedMeshRenderer>();
        }

        private float ShapeWeight(string path, string shape)
        {
            SkinnedMeshRenderer renderer = TrackRenderer(path);
            return renderer.GetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(shape));
        }

        /// <summary>
        /// 生成が演出の Udon に渡した表示用 Animator が置いた車両のルートにあり、渡したレイヤーの状態を引けるか。rightShown が偽なら、右は使わない（-1）。
        /// 状態が見つからない Play は警告を出すだけで止まらないので、先に確かめる（T1 の「T7 への引き継ぎ」）。
        /// </summary>
        private void AssertTrackStates(bool rightShown)
        {
            UdonBehaviour effects = EffectsUdon;
            var display = Read<Animator>(effects, nameof(Effects.trackAnimator));
            Assert.That(display != null, Is.True, "生成が表示用の Animator を渡していない");
            Assert.That(display.gameObject, Is.SameAs(_vehicleRoot), "表示用の Animator が置いた車両のルートにない");
            Assert.That(display.enabled, Is.True, "使える側があるのに表示用の Animator が無効");
            int leftLayer = Read<int>(effects, nameof(Effects.leftTrackLayer));
            Assert.That(leftLayer, Is.EqualTo(0), "左のレイヤー");
            Assert.That(display.HasState(leftLayer, Read<int>(effects, nameof(Effects.leftTrackState))), Is.True, "左のレイヤーに、渡した状態がない");
            int rightLayer = Read<int>(effects, nameof(Effects.rightTrackLayer));
            if (rightShown)
            {
                Assert.That(rightLayer, Is.EqualTo(1), "右のレイヤー");
                Assert.That(display.HasState(rightLayer, Read<int>(effects, nameof(Effects.rightTrackState))), Is.True, "右のレイヤーに、渡した状態がない");
            }
            else
            {
                Assert.That(rightLayer, Is.EqualTo(-1), "クリップのない右は使わない");
            }
        }

        /// <summary>
        /// seconds 秒（かつ 10 フレーム以上）、フレームの終わりごとに、左右の速さ・位相と Renderer の重みを残す。eachFrame は、各フレームを待つ前に呼ぶ。
        /// フレームの終わりは、演出の Udon が Update で位相を入れ、Animator が評価した後。コルーチンを null で再開した所では、Animator がまだそのフレームを評価していない。
        /// </summary>
        private IEnumerator RecordTracks(List<TrackFrame> frames, float seconds, System.Action eachFrame = null)
        {
            UdonBehaviour effects = EffectsUdon;
            SkinnedMeshRenderer left = TrackRenderer(TestWorkspace.GeneratedLeftTrackPath);
            SkinnedMeshRenderer right = TrackRenderer(TestWorkspace.GeneratedRightTrackPath);
            int leftShape = left.sharedMesh.GetBlendShapeIndex(TestWorkspace.LeftTrackShape);
            int rightShape = right.sharedMesh.GetBlendShapeIndex(TestWorkspace.RightTrackShape);
            Assert.That(leftShape >= 0 && rightShape >= 0, Is.True, "履帯のメッシュにシェイプキーがない（判定にならない）");
            float start = Time.time;
            int first = frames.Count;
            while (Time.time - start < seconds || frames.Count - first < 10)
            {
                eachFrame?.Invoke();
                yield return new WaitForEndOfFrame();
                frames.Add(new TrackFrame
                {
                    LeftSpeed = Read<float>(effects, nameof(Effects.leftSpeed)),
                    RightSpeed = Read<float>(effects, nameof(Effects.rightSpeed)),
                    LeftPhase = Read<float>(effects, nameof(Effects.leftTrackPhase)),
                    RightPhase = Read<float>(effects, nameof(Effects.rightTrackPhase)),
                    LeftWeight = left.GetBlendShapeWeight(leftShape),
                    RightWeight = right.GetBlendShapeWeight(rightShape),
                    Seconds = Effects.FrameSeconds(Time.deltaTime)
                });
            }
        }

        /// <summary>
        /// 毎フレーム、左の重みが位相どおりで、右の重みは rightShown なら位相どおり、そうでなければメッシュの初期値 0 のまま。
        /// 2 フレーム目からは、位相が前のフレームから「その側の速さ × 進めた秒数 ÷ 周期」だけ進んだか（周期 0 は使えない値で、位相を変えない）。
        /// </summary>
        private static void AssertTracksFollow(List<TrackFrame> frames, string step, float leftCycle, float rightCycle, bool rightShown)
        {
            for (int index = 0; index < frames.Count; index++)
            {
                TrackFrame frame = frames[index];
                string at = $"{step}：{index} フレーム目（{frame}）";
                Assert.That(frame.LeftWeight, Is.EqualTo(TrackWeight(frame.LeftPhase)).Within(TrackWeightTolerance), at + "：左の重みが位相どおりでない");
                Assert.That(frame.RightWeight, Is.EqualTo(rightShown ? TrackWeight(frame.RightPhase) : 0f).Within(TrackWeightTolerance),
                    at + (rightShown ? "：右の重みが位相どおりでない" : "：クリップのない右の重みが動いた"));
                if (index == 0)
                {
                    continue;
                }

                TrackFrame previous = frames[index - 1];
                Assert.That(PhaseDifference(ExpectedPhase(previous.LeftPhase, frame.LeftSpeed, frame.Seconds, leftCycle), frame.LeftPhase),
                    Is.EqualTo(0f).Within(TrackPhaseTolerance), at + "：左の位相が、進んだ距離を周期で割った分だけ進んでいない");
                Assert.That(PhaseDifference(ExpectedPhase(previous.RightPhase, frame.RightSpeed, frame.Seconds, rightCycle), frame.RightPhase),
                    Is.EqualTo(0f).Within(TrackPhaseTolerance), at + "：右の位相が、進んだ距離を周期で割った分だけ進んでいない");
            }
        }

        private static float ExpectedPhase(float previous, float speed, float seconds, float cycle)
        {
            return cycle > 0f ? previous + speed * seconds / cycle : previous;
        }

        /// <summary>記録の間に、その側の位相が進んだ量（周期の数。1 フレームごとの差を折り返して足す）。</summary>
        private static float TrackAdvance(List<TrackFrame> frames, bool left)
        {
            float total = 0f;
            for (int index = 1; index < frames.Count; index++)
            {
                total += left
                    ? PhaseDifference(frames[index - 1].LeftPhase, frames[index].LeftPhase)
                    : PhaseDifference(frames[index - 1].RightPhase, frames[index].RightPhase);
            }

            return total;
        }

        [UnityTest]
        public IEnumerator 履帯のクリップを結線して生成した車両は前進すると左右の履帯の重みが毎フレーム位相どおりで位相は各側の周期で距離どおりに進む()
        {
            yield return Place(settings: TrackSettings(leftOnly: false));
            AssertTrackStates(rightShown: true);

            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            var frames = new List<TrackFrame>();
            yield return RecordTracks(frames, 2f);

            // 各側の周期は、毎フレームの進みで見る（左右の周期を取り違えて結線すると、ここで落ちる）。
            AssertTracksFollow(frames, "前進", LeftTrackCycle, RightTrackCycle, rightShown: true);
            Assert.That(TrackAdvance(frames, left: true), Is.GreaterThan(0.2f), "左の位相が前へ進んでいない（判定にならない）");
            Assert.That(TrackAdvance(frames, left: false), Is.GreaterThan(0.1f), "右の位相が前へ進んでいない（判定にならない）");
        }

        [UnityTest]
        public IEnumerator 後退すると左右の履帯の重みが位相どおりに戻り止まった後も複数フレーム同じ位相と重みを保つ()
        {
            yield return Place(settings: TrackSettings(leftOnly: false));
            AssertTrackStates(rightShown: true);

            SetInput(-1f, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            var reverse = new List<TrackFrame>();
            yield return RecordTracks(reverse, 2f);

            AssertTracksFollow(reverse, "後退", LeftTrackCycle, RightTrackCycle, rightShown: true);
            Assert.That(TrackAdvance(reverse, left: true), Is.LessThan(-0.2f), "左の位相が後ろへ戻っていない");
            Assert.That(TrackAdvance(reverse, left: false), Is.LessThan(-0.1f), "右の位相が後ろへ戻っていない");

            SetInput(0f, 0f, 1f);
            yield return WaitDisplayStopped();
            var stopped = new List<TrackFrame>();
            yield return RecordTracks(stopped, 1f);

            // 止めた後に車体がわずかに動くことがある（T6）。動いたフレームも位相どおりかを見たうえで、速さ 0 のフレームでは位相も重みも前のフレームのまま。
            AssertTracksFollow(stopped, "停止", LeftTrackCycle, RightTrackCycle, rightShown: true);
            int held = 0;
            for (int index = 1; index < stopped.Count; index++)
            {
                TrackFrame frame = stopped[index];
                TrackFrame previous = stopped[index - 1];
                if (frame.LeftSpeed != 0f || frame.RightSpeed != 0f)
                {
                    continue;
                }

                held++;
                string at = $"停止：{index} フレーム目（{frame}）";
                Assert.That(frame.LeftPhase, Is.EqualTo(previous.LeftPhase), at + "：止まっているのに左の位相が動いた");
                Assert.That(frame.RightPhase, Is.EqualTo(previous.RightPhase), at + "：止まっているのに右の位相が動いた");
                Assert.That(frame.LeftWeight, Is.EqualTo(previous.LeftWeight).Within(1e-3f), at + "：止まっているのに左の重みが動いた");
                Assert.That(frame.RightWeight, Is.EqualTo(previous.RightWeight).Within(1e-3f), at + "：止まっているのに右の重みが動いた");
            }

            Assert.That(held, Is.GreaterThanOrEqualTo(10), "速さ 0 のフレームが 10 に足りない（判定にならない）");

            // Animator が既定の状態（位相 0）に戻っても、位相が 0 の近くなら重みでは見分けられない。片側でも 0 から離れていれば見分けられる。
            TrackFrame last = stopped[stopped.Count - 1];
            Assert.That(Mathf.Max(Mathf.Abs(PhaseDifference(0f, last.LeftPhase)), Mathf.Abs(PhaseDifference(0f, last.RightPhase))), Is.GreaterThanOrEqualTo(0.02f),
                "止まった位相が左右とも 0 の近く（既定の状態と見分けられず、保つかの判定にならない）");
        }

        [UnityTest]
        public IEnumerator 右の履帯のクリップがない車両でも左の重みは位相どおりに動き右の重みは動かずエンジン音と被弾と破壊と復活は続く()
        {
            yield return PlaceWithShooter(TrackSettings(leftOnly: true));
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 2f));
            yield return WaitReady(_vehicle);
            AssertTrackStates(rightShown: false);
            AudioSource engine = EngineSource();
            yield return Board();
            StopAdapters();
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            var driving = new List<TrackFrame>();
            yield return RecordTracks(driving, 1.5f);

            AssertTracksFollow(driving, "右のクリップなしで前進", LeftTrackCycle, RightTrackCycle, rightShown: false);
            Assert.That(TrackAdvance(driving, left: true), Is.GreaterThan(0.3f), "左の位相が前へ進んでいない（判定にならない）");
            Assert.That(engine.isPlaying, Is.True, "片側のクリップがないとエンジン音が鳴らない");
            Assert.That(engine.pitch, Is.GreaterThan(_settings.engineIdlePitch + 0.001f), "走ってもエンジン音の高さが上がらない");

            InjectHit(LifeUdon, LocalId, ShooterIndex, 1, RespawnGeneration);
            Assert.That(Health, Is.EqualTo(75), "片側のクリップがないと被弾しない");
            var hit = new List<TrackFrame>();
            yield return RecordTracks(hit, 0.3f);
            AssertTracksFollow(hit, "被弾の後", LeftTrackCycle, RightTrackCycle, rightShown: false);

            UdonBehaviour effects = EffectsUdon;
            int generation = Read<int>(effects, nameof(Effects.lifeGeneration));
            DestroyByHits(2);
            yield return null;
            Assert.That(Flag(effects, nameof(Effects.lifeDestroyed)), Is.True, "破壊されない");
            var destroyed = new List<TrackFrame>();
            yield return RecordTracks(destroyed, 0.5f, () => Body.velocity = _vehicleRoot.transform.forward * 3f);
            Assert.That(DisplayVelocity.magnitude, Is.GreaterThan(0.5f), "押されていない（判定にならない）");
            foreach (TrackFrame frame in destroyed)
            {
                string at = $"破壊の間（{frame}）";
                Assert.That(frame.LeftPhase, Is.EqualTo(destroyed[0].LeftPhase), at + "：押されて左の位相が動いた");
                Assert.That(frame.LeftWeight, Is.EqualTo(destroyed[0].LeftWeight).Within(1e-3f), at + "：押されて左の重みが動いた");
                Assert.That(frame.LeftWeight, Is.EqualTo(TrackWeight(frame.LeftPhase)).Within(TrackWeightTolerance), at + "：左の重みが位相どおりでない");
                Assert.That(frame.RightWeight, Is.EqualTo(0f).Within(TrackWeightTolerance), at + "：クリップのない右の重みが動いた");
            }

            float deadline = Time.realtimeSinceStartup + 10f;
            while (Read<int>(effects, nameof(Effects.lifeGeneration)) == generation && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Read<int>(effects, nameof(Effects.lifeGeneration)), Is.EqualTo(generation + 1), "復活しない");

            // 新しい世代を読んだフレームの終わり。初期化した位相 0 を、そのフレームで Animator に入れている。
            yield return new WaitForEndOfFrame();
            Assert.That(Read<float>(effects, nameof(Effects.leftTrackPhase)), Is.EqualTo(0f), "復活の直後の左の位相");
            Assert.That(ShapeWeight(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape),
                Is.EqualTo(TestWorkspace.TrackBaseWeight).Within(TrackWeightTolerance), "復活の直後の左の重みが位相 0 でない");
            Assert.That(ShapeWeight(TestWorkspace.GeneratedRightTrackPath, TestWorkspace.RightTrackShape),
                Is.EqualTo(0f).Within(TrackWeightTolerance), "クリップのない右の重みが動いた");
        }

        [UnityTest]
        public IEnumerator 左の周期を使えない値にして再適用すると左の重みは位相0のまま右の履帯とエンジン音と被弾は続く()
        {
            yield return PlaceWithShooter(TrackSettings(leftOnly: false));
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.leftTrackCycleMeters = 0f));
            yield return WaitReady(_vehicle);
            AssertTrackStates(rightShown: true);
            AudioSource engine = EngineSource();
            yield return Board();
            StopAdapters();
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            var driving = new List<TrackFrame>();
            yield return RecordTracks(driving, 1.5f);

            AssertTracksFollow(driving, "左の周期 0 で前進", 0f, RightTrackCycle, rightShown: true);
            Assert.That(driving.Select(frame => frame.LeftPhase), Is.All.EqualTo(0f), "使えない周期の左の位相が動いた");
            Assert.That(driving.Select(frame => frame.LeftSpeed).Max(), Is.GreaterThan(0.1f), "左が走っていない（判定にならない）");
            Assert.That(TrackAdvance(driving, left: false), Is.GreaterThan(0.2f), "右の位相が前へ進まない");
            Assert.That(engine.isPlaying, Is.True, "左の周期が使えないとエンジン音が鳴らない");
            Assert.That(engine.pitch, Is.GreaterThan(_settings.engineIdlePitch + 0.001f), "走ってもエンジン音の高さが上がらない");

            InjectHit(LifeUdon, LocalId, ShooterIndex, 1, RespawnGeneration);
            Assert.That(Health, Is.EqualTo(75), "左の周期が使えないと被弾しない");
            var hit = new List<TrackFrame>();
            yield return RecordTracks(hit, 0.3f);
            AssertTracksFollow(hit, "被弾の後", 0f, RightTrackCycle, rightShown: true);
            Assert.That(TrackAdvance(hit, left: false), Is.Not.EqualTo(0f), "被弾の後に右の位相が止まった");
        }

        [UnityTest]
        public IEnumerator Play中に左右の周期を変えて再適用すると生成し直さずに位相が新しい周期で距離どおりに進む()
        {
            yield return Place(settings: TrackSettings(leftOnly: false));
            AssertTrackStates(rightShown: true);
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            var before = new List<TrackFrame>();
            yield return RecordTracks(before, 0.5f);
            AssertTracksFollow(before, "変える前", LeftTrackCycle, RightTrackCycle, rightShown: true);

            // 元の周期（左 1・右 1.5）と比べて、左は長く・右は短くする。取り違えや古い周期のままなら、毎フレームの進みが合わない。
            const float leftCycle = 2.5f;
            const float rightCycle = 0.75f;
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w =>
            {
                w.leftTrackCycleMeters = leftCycle;
                w.rightTrackCycleMeters = rightCycle;
            }));
            Assert.That(Read<float>(EffectsUdon, nameof(Effects.leftTrackCycleMeters)), Is.EqualTo(leftCycle), "左の周期が演出の Udon に入らない");
            Assert.That(Read<float>(EffectsUdon, nameof(Effects.rightTrackCycleMeters)), Is.EqualTo(rightCycle), "右の周期が演出の Udon に入らない");

            // 再適用で車両は最初の位置に戻って止まり、位相は 0 に戻る（FX-TUN-01）。もう一度走らせる。
            yield return WaitReady(_vehicle);
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            var after = new List<TrackFrame>();
            yield return RecordTracks(after, 1f);

            AssertTracksFollow(after, "変えた後", leftCycle, rightCycle, rightShown: true);
            Assert.That(TrackAdvance(after, left: true), Is.GreaterThan(0.1f), "左の位相が前へ進んでいない（判定にならない）");
            Assert.That(TrackAdvance(after, left: false), Is.GreaterThan(0.3f), "右の位相が前へ進んでいない（判定にならない）");
        }
    }
}
