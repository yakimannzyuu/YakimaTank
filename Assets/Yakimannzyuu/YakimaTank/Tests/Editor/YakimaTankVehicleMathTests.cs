using NUnit.Framework;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankVehicleMathTests
    {
        private const float Drive = 12000f;
        private const float MaxForward = 10f;
        private const float MaxReverse = 4f;
        private const float Brake = 60000f;
        private const float IdleBrake = 20000f;

        [Test]
        public void 入力は前後と旋回をマイナス1から1にブレーキを0から1に丸める()
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                vehicle.SetDriveInput(2f, -3f, 5f);
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.EqualTo(new[] { 1f, -1f, 1f }));
                vehicle.SetDriveInput(0.5f, 0.25f, -1f);
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.EqualTo(new[] { 0.5f, 0.25f, 0f }));
                vehicle.SetDriveInput(float.NaN, float.PositiveInfinity, float.NaN);
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.EqualTo(new[] { 0f, 1f, 0f }),
                    "有限でない値は中立か上限にし、形式3へ壊れた値を流さない");
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void オーナーでなければ走行の入力を受けず外したときに入力を0にする()
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                vehicle.SetDriveInput(1f, 1f, 1f);
                vehicle._SetAuthority(false);
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.EqualTo(new[] { 0f, 0f, 0f }), "外したら 0");
                vehicle.SetDriveInput(0.5f, 0.5f, 0.5f);
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.EqualTo(new[] { 0f, 0f, 0f }), "オーナーでない間は受けない");
                vehicle._SetAuthority(true);
                vehicle.SetDriveInput(0.5f, 0.5f, 0.5f);
                Assert.That(vehicle.throttleInput, Is.EqualTo(0.5f));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        // ---- 採用入力の確定（3A-1・3A-3、RF-06） ----

        [TestCase(true, true, true, YakimaTankVehicle.InputSourceBlocked)]
        [TestCase(true, false, false, YakimaTankVehicle.InputSourceBlocked)]
        [TestCase(false, true, true, YakimaTankVehicle.InputSourceManual)]
        [TestCase(false, true, false, YakimaTankVehicle.InputSourceDirect)]
        [TestCase(false, false, true, YakimaTankVehicle.InputSourceDirect)]
        [TestCase(false, false, false, YakimaTankVehicle.InputSourceDirect)]
        public void 有効な入力元は破壊中を最優先に座席の手動次に直接注入の順で1つだけ選ぶ(
            bool destroyed, bool seated, bool hasControl, int expected)
        {
            Assert.That(YakimaTankVehicle.SelectInputSource(destroyed, seated, hasControl), Is.EqualTo(expected));
        }

        [Test]
        public void 採用入力の出所は直接注入で直接降りるとなしになり前の入力を残さない()
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceNone), "最初は入力なし");
                vehicle.SetDriveInput(0.5f, 0.25f, 0.5f);
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceDirect));
                vehicle._SetLocalDriver(true);
                vehicle._SetLocalDriver(false);
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceNone), "降りたら出所も消す");
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.All.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void 所有権を外すと採用入力の出所もなしになり直接注入を受けない()
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                vehicle.SetDriveInput(1f, 1f, 1f);
                vehicle._SetAuthority(false);
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceNone));
                vehicle.SetDriveInput(1f, 1f, 1f);
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceNone), "保留中の前の入力を使わない");
                Assert.That(new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput }, Is.All.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void 前進の入力では入力の割合だけ駆動トルクを掛ける()
        {
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(0.5f, 2f, Drive, MaxForward, MaxReverse), Is.EqualTo(6000f));
        }

        [Test]
        public void 後退の入力では負の駆動トルクを掛ける()
        {
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(-1f, -1f, Drive, MaxForward, MaxReverse), Is.EqualTo(-Drive));
        }

        [Test]
        public void 進む向きの最高速度に達したら駆動しない()
        {
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(1f, MaxForward, Drive, MaxForward, MaxReverse), Is.EqualTo(0f));
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(-1f, -MaxReverse, Drive, MaxForward, MaxReverse), Is.EqualTo(0f));
        }

        [Test]
        public void 逆へ動いている間は入力の向きに駆動しない()
        {
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(1f, -2f, Drive, MaxForward, MaxReverse), Is.EqualTo(0f));
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(-1f, 2f, Drive, MaxForward, MaxReverse), Is.EqualTo(0f));
        }

        [Test]
        public void ほぼ止まっていれば逆向きの入力でも駆動する()
        {
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(1f, -0.2f, Drive, MaxForward, MaxReverse), Is.EqualTo(Drive));
        }

        [Test]
        public void 入力がなければ駆動しない()
        {
            Assert.That(YakimaTankVehicle.CalculateDriveTorque(0f, 0f, Drive, MaxForward, MaxReverse), Is.EqualTo(0f));
        }

        [Test]
        public void ブレーキ入力の割合だけブレーキトルクを掛ける()
        {
            Assert.That(YakimaTankVehicle.CalculateBrakeTorque(1f, 0f, 0.5f, 3f, Brake, IdleBrake), Is.EqualTo(30000f));
        }

        [Test]
        public void 何も入力していない間は停止中のブレーキを掛ける()
        {
            Assert.That(YakimaTankVehicle.CalculateBrakeTorque(0f, 0f, 0f, 0f, Brake, IdleBrake), Is.EqualTo(IdleBrake));
        }

        [Test]
        public void 旋回の入力だけなら停止中のブレーキを掛けない()
        {
            Assert.That(YakimaTankVehicle.CalculateBrakeTorque(0f, 1f, 0f, 0f, Brake, IdleBrake), Is.EqualTo(0f));
        }

        [Test]
        public void 進行方向と逆の入力ではまずブレーキで止める()
        {
            Assert.That(YakimaTankVehicle.CalculateBrakeTorque(-1f, 0f, 0f, 3f, Brake, IdleBrake), Is.EqualTo(Brake));
        }

        [Test]
        public void ブレーキ入力は0から1に丸める()
        {
            Assert.That(YakimaTankVehicle.CalculateBrakeTorque(1f, 0f, 2f, 3f, Brake, IdleBrake), Is.EqualTo(Brake));
        }

        [Test]
        public void 旋回の角速度は目標へ角加速度の分だけ近づく()
        {
            Assert.That(YakimaTankVehicle.CalculateYawRate(0f, 1f, 30f, 90f, 0.02f), Is.EqualTo(1.8f).Within(1e-5f));
        }

        [Test]
        public void 旋回の角速度は目標を越えない()
        {
            Assert.That(YakimaTankVehicle.CalculateYawRate(29.5f, 1f, 30f, 90f, 0.02f), Is.EqualTo(30f).Within(1e-5f));
        }

        [Test]
        public void 旋回の入力を離すと角速度は0へ戻る()
        {
            Assert.That(YakimaTankVehicle.CalculateYawRate(10f, 0f, 30f, 90f, 0.02f), Is.EqualTo(8.2f).Within(1e-5f));
        }

        [Test]
        public void 左への旋回は負の角速度になる()
        {
            Assert.That(YakimaTankVehicle.CalculateYawRate(0f, -1f, 30f, 90f, 1f), Is.EqualTo(-30f).Within(1e-5f));
        }

        [Test]
        public void ブレーキの減速はブレーキのトルクを転輪の半径と質量で割った値()
        {
            Assert.That(YakimaTankVehicle.BrakeDeceleration(IdleBrake, 0.4f, 20000f), Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(YakimaTankVehicle.BrakeDeceleration(Brake, 0.4f, 20000f), Is.EqualTo(7.5f).Within(1e-5f));
            Assert.That(YakimaTankVehicle.BrakeDeceleration(IdleBrake, 0f, 20000f), Is.EqualTo(0f), "半径が分からない");
        }

        [Test]
        public void 駆動していない車両は押す加速の前後の分がブレーキの減速を超えると張り付きを外す()
        {
            Assert.That(YakimaTankVehicle.ReleasesForPush(5f, 2.5f, false), Is.True, "前へ押す");
            Assert.That(YakimaTankVehicle.ReleasesForPush(-5f, 2.5f, false), Is.True, "後ろへ押す");
            Assert.That(YakimaTankVehicle.ReleasesForPush(2f, 2.5f, false), Is.False, "ブレーキの方が強い");
            Assert.That(YakimaTankVehicle.ReleasesForPush(5f, 7.5f, false), Is.False, "ブレーキを踏んでいる");
            Assert.That(YakimaTankVehicle.ReleasesForPush(0f, 0f, false), Is.False, "押されていない");
            Assert.That(YakimaTankVehicle.ReleasesForPush(5f, 2.5f, true), Is.False, "駆動している車輪は張り付かない");
        }

        [Test]
        public void ブレーキの代わりの減速は速度を0へ向けて減らし0を越えない()
        {
            Assert.That(YakimaTankVehicle.ApplyBrake(1f, 2.5f, 0.02f), Is.EqualTo(0.95f).Within(1e-5f));
            Assert.That(YakimaTankVehicle.ApplyBrake(-1f, 2.5f, 0.02f), Is.EqualTo(-0.95f).Within(1e-5f));
            Assert.That(YakimaTankVehicle.ApplyBrake(0.01f, 2.5f, 0.02f), Is.EqualTo(0f));
        }
    }
}
