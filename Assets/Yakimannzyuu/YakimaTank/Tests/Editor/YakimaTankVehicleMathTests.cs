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

        private static float[] Adopted(YakimaTankVehicle vehicle)
        {
            return new[] { vehicle.throttleInput, vehicle.steerInput, vehicle.brakeInput };
        }

        [Test]
        public void 直接の要求は物理の更新まで採用せず採用で前後と旋回をマイナス1から1にブレーキを0から1に丸める()
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                vehicle.SetDriveInput(2f, -3f, 5f);
                Assert.That(Adopted(vehicle), Is.All.EqualTo(0f), "要求しただけで採用した");
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceNone));
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.EqualTo(new[] { 1f, -1f, 1f }));
                vehicle.SetDriveInput(0.5f, 0.25f, -1f);
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.EqualTo(new[] { 0.5f, 0.25f, 0f }));
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.EqualTo(new[] { 0.5f, 0.25f, 0f }), "次の要求まで同じ値を使い続けない");
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        private static readonly float[] NotFinite = { float.NaN, float.PositiveInfinity, float.NegativeInfinity };

        [TestCaseSource(nameof(NotFinite))]
        public void 有限でない入力は直接でも手動でも全開にせず中立にし有限の成分は残す(float broken)
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                Assert.That(YakimaTankVehicle.FiniteOrZero(broken), Is.EqualTo(0f));
                Assert.That(YakimaTankVehicle.ControlThrottle(broken, YakimaTankControlState.GearForward), Is.EqualTo(0f));
                Assert.That(YakimaTankVehicle.ControlThrottle(broken, YakimaTankControlState.GearReverse), Is.EqualTo(0f));

                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                vehicle.SetDriveInput(broken, broken, broken);
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.All.EqualTo(0f), "直接");
                vehicle.SetDriveInput(broken, 0.5f, broken);
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.EqualTo(new[] { 0f, 0.5f, 0f }), "直接の有限の成分");

                var control = gameObject.AddComponent<YakimaTankControlState>();
                vehicle.control = control;
                vehicle._SetLocalDriver(true);
                control.throttle = broken;
                control.steering = broken;
                control.brake = broken;
                vehicle._ResolveInput();
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceManual));
                Assert.That(Adopted(vehicle), Is.All.EqualTo(0f), "手動");
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [TestCase(0f, 0f)]
        [TestCase(-0.25f, -0.25f)]
        [TestCase(float.MaxValue, float.MaxValue)]
        [TestCase(-float.MaxValue, -float.MaxValue)]
        public void 有限の値は中立にしない(float value, float expected)
        {
            Assert.That(YakimaTankVehicle.FiniteOrZero(value), Is.EqualTo(expected));
        }

        [Test]
        public void 入力元が変わると前の入力を残さず手動の間に届いた直接の要求を降りた後に使わない()
        {
            var gameObject = new GameObject("Vehicle");
            try
            {
                var vehicle = gameObject.AddComponent<YakimaTankVehicle>();
                var control = gameObject.AddComponent<YakimaTankControlState>();
                vehicle.control = control;
                vehicle.SetDriveInput(1f, 1f, 1f);
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.All.EqualTo(1f), "直接（判定にならない）");

                vehicle._SetLocalDriver(true);
                control.steering = 0.25f;
                vehicle._ResolveInput();
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceManual));
                Assert.That(Adopted(vehicle), Is.EqualTo(new[] { 0f, 0.25f, 0f }), "直接の入力が手動に残った");

                vehicle.SetDriveInput(1f, 1f, 1f);
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.EqualTo(new[] { 0f, 0.25f, 0f }), "手動の間の直接の要求を採用した");
                vehicle._SetLocalDriver(false);
                vehicle._ResolveInput();
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceDirect));
                Assert.That(Adopted(vehicle), Is.All.EqualTo(0f), "手動の間の直接の要求を降りた後に使った");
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
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.All.EqualTo(1f), "外す前（判定にならない）");
                vehicle._SetAuthority(false);
                Assert.That(Adopted(vehicle), Is.All.EqualTo(0f), "外したら 0");
                vehicle.SetDriveInput(0.5f, 0.5f, 0.5f);
                vehicle._SetAuthority(true);
                vehicle._ResolveInput();
                Assert.That(Adopted(vehicle), Is.All.EqualTo(0f), "オーナーでない間の要求か、外す前の要求を使った");
                vehicle.SetDriveInput(0.5f, 0.5f, 0.5f);
                vehicle._ResolveInput();
                Assert.That(vehicle.throttleInput, Is.EqualTo(0.5f));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        // ---- 採用入力の確定（3A-1・3A-3、RF-06） ----

        [TestCase(true, true, true, true, true, YakimaTankVehicle.InputSourceBlocked)]
        [TestCase(true, false, false, false, false, YakimaTankVehicle.InputSourceBlocked)]
        [TestCase(false, true, true, false, false, YakimaTankVehicle.InputSourceManual)]
        [TestCase(false, true, true, true, true, YakimaTankVehicle.InputSourceManual)]
        [TestCase(false, true, true, true, false, YakimaTankVehicle.InputSourceManual)]
        [TestCase(false, false, true, true, true, YakimaTankVehicle.InputSourceBot)]
        [TestCase(false, false, true, true, false, YakimaTankVehicle.InputSourceBlocked)]
        [TestCase(false, true, false, false, false, YakimaTankVehicle.InputSourceDirect)]
        [TestCase(false, false, true, false, false, YakimaTankVehicle.InputSourceDirect)]
        [TestCase(false, false, false, false, false, YakimaTankVehicle.InputSourceDirect)]
        public void 有効な入力元は停止と保留を最優先に手動とBotと直接の要求の順で1つだけ選び資格のないBotは直接へ戻さず止める(
            bool blocked, bool seated, bool hasControl, bool botControls, bool botReady, int expected)
        {
            Assert.That(YakimaTankVehicle.SelectInputSource(blocked, seated, hasControl, botControls, botReady), Is.EqualTo(expected));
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
                vehicle._ResolveInput();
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
                vehicle._ResolveInput();
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceDirect), "外す前（判定にならない）");
                vehicle._SetAuthority(false);
                Assert.That(vehicle.adoptedInputSource, Is.EqualTo(YakimaTankVehicle.InputSourceNone));
                vehicle.SetDriveInput(1f, 1f, 1f);
                Assert.That(new[] { vehicle.directThrottle, vehicle.directSteer, vehicle.directBrake }, Is.All.EqualTo(0f), "要求を覚えた");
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
