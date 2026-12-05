using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Effects = Yakimannzyuu.YakimaTank.YakimaTankVehicleEffects;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 生成した車両の走行の演出（基本演出 SPEC の FX-DRV-01・FX-TUN-01）。生成が配線した演出の Udon を、Udon VM の上で動かす。
    /// エンジン音・生死・履帯のクリップの試験も、ここに足す。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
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
