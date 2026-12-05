using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Effects = Yakimannzyuu.YakimaTank.YakimaTankVehicleEffects;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 生成した車両の走行の演出（基本演出 SPEC の FX-DRV-01・FX-WHL-01・FX-TUN-01・FX-ENG-01・FX-LIF-01）。生成が配線した演出の Udon を、Udon VM の上で動かす。
    /// 履帯のクリップの試験も、ここに足す。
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

            // 同じ世代のまま走らせても、もう一度は初期化しない。
            yield return WaitReady(_vehicle);
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(1f);
            Assert.That(Read<int>(effects, nameof(Effects.lifeGeneration)), Is.EqualTo(generation + 1));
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
            YakimaTankSetupSettings working = Working(w =>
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
    }
}
