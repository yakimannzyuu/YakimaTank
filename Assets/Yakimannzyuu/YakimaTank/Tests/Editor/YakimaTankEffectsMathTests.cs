using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UdonSharp;
using UnityEngine;
using UnityEngine.TestTools;
using Effects = Yakimannzyuu.YakimaTank.YakimaTankVehicleEffects;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// 走行の演出の計算と、演出 Udon が輪と履帯の位相を進める所（基本演出 SPEC の FX-DRV-01・FX-WHL-01・FX-TRK-01、#14 T4）と、
    /// エンジン音と生存の状態の反映（FX-ENG-01・FX-LIF-01、#14 T6）。履帯の表示に位相を入れるか（FX-TRK-01、#14 T7）。破壊の表示（FX-DST-01・FX-DST-02、#15 S6）。
    /// </summary>
    public class YakimaTankEffectsMathTests
    {
        private const float Tolerance = 1e-4f;
        private const float AngleTolerance = 0.01f;
        private const float HalfWidth = 1f;

        private static readonly Quaternion Tilted = Quaternion.Euler(0f, 0f, 90f);

        /// <summary>TestWorkspace の転輪と同じく、円柱を Z 軸まわりに 90° 傾けた輪。ローカルの −Y が車体の +X になる。</summary>
        private static readonly Vector3 TiltedAxis = new Vector3(0f, -1f, 0f);

        private GameObject _root;
        private Effects _effects;
        private AudioSource _source;
        private AudioClip _clip;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Vehicle");
            var holder = new GameObject("Effects");
            holder.transform.SetParent(_root.transform, false);
            _effects = holder.AddComponent<Effects>();
            _effects.root = _root.transform;
            _effects.halfTrackWidth = HalfWidth;
            _effects.animateRoadWheels = true;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            if (_clip != null)
            {
                Object.DestroyImmediate(_clip);
            }
        }

        // ---- 左右の速さ（FX-DRV-01） ----

        [TestCase(2f, 0f, 2f, 2f)]
        [TestCase(-2f, 0f, -2f, -2f)]
        [TestCase(2f, 0.5f, 2.5f, 1.5f)]
        [TestCase(0f, 1f, 1f, -1f)]
        [TestCase(1f, 1f, 2f, 0f)]
        public void 左の速さは前進の速さに旋回の速さと間隔の半分の積を足し右は引く(float forward, float yaw, float left, float right)
        {
            Assert.That(Effects.LeftTrackSpeed(forward, yaw, HalfWidth), Is.EqualTo(left).Within(Tolerance), "左");
            Assert.That(Effects.RightTrackSpeed(forward, yaw, HalfWidth), Is.EqualTo(right).Within(Tolerance), "右");
        }

        [Test]
        public void 前進の速さと旋回の速さは車両のルートの前と上の向きに写すので傾いたルートでも同じ()
        {
            Quaternion rotation = Quaternion.Euler(20f, 35f, -15f);
            Vector3 velocity = rotation * new Vector3(0f, 0f, 2f);
            Vector3 angular = rotation * new Vector3(0f, 0.5f, 0f);
            Assert.That(Effects.ForwardSpeed(velocity, rotation * Vector3.forward), Is.EqualTo(2f).Within(Tolerance));
            Assert.That(Effects.YawRate(angular, rotation * Vector3.up), Is.EqualTo(0.5f).Within(Tolerance));
        }

        [Test]
        public void 演出のUdonは傾いたルートでも前と上の向きの成分だけから左右の速さを求める()
        {
            Quaternion rotation = Quaternion.Euler(20f, 35f, -15f);
            _root.transform.rotation = rotation;
            Begin();
            Vector3 velocity = rotation * new Vector3(3f, -1f, 2f);
            Vector3 angular = rotation * new Vector3(0.7f, 0.5f, 0.4f);
            _effects._Advance(velocity, angular, 1f);
            Assert.That(_effects.leftSpeed, Is.EqualTo(2.5f).Within(Tolerance), "左");
            Assert.That(_effects.rightSpeed, Is.EqualTo(1.5f).Within(Tolerance), "右");
        }

        [Test]
        public void 横と上下の速さと縦と横の軸まわりの回転だけでは左右の履帯は進まない()
        {
            Quaternion rotation = Quaternion.Euler(20f, 35f, -15f);
            _root.transform.rotation = rotation;
            Begin();
            _effects._Advance(rotation * new Vector3(3f, -2f, 0f), rotation * new Vector3(1f, 0f, 1f), 1f);
            Assert.That(_effects.leftSpeed, Is.EqualTo(0f), "左");
            Assert.That(_effects.rightSpeed, Is.EqualTo(0f), "右");
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0f), "左の位相");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0f), "右の位相");
        }

        [Test]
        public void 側ごとに速さの大きさが0点01未満なら0にする()
        {
            Assert.That(Effects.StopIfSlow(0.009f), Is.EqualTo(0f));
            Assert.That(Effects.StopIfSlow(-0.009f), Is.EqualTo(0f));
            Assert.That(Effects.StopIfSlow(0.01f), Is.EqualTo(0.01f), "境目は動いている");
            Assert.That(Effects.StopIfSlow(-2f), Is.EqualTo(-2f));
            Assert.That(Effects.StopIfSlow(float.NaN), Is.EqualTo(0f), "NaN");
            Assert.That(Effects.StopIfSlow(float.PositiveInfinity), Is.EqualTo(0f), "無限大");

            Begin();
            Drive(0.005f, 0.01f);
            Assert.That(_effects.leftSpeed, Is.EqualTo(0.015f).Within(1e-6f), "左は動いている");
            Assert.That(_effects.rightSpeed, Is.EqualTo(0f), "右だけ止まる");
        }

        [Test]
        public void 間隔の半分は転輪の中心のxを側ごとに平均した左右の差の半分()
        {
            Assert.That(Effects.HalfTrackWidth(new[] { -1.2f, -1.0f }, new[] { 1.0f }), Is.EqualTo(1.05f).Within(Tolerance), "左右で数が違う");
            Assert.That(Effects.HalfTrackWidth(new[] { 1.0f }, new[] { -1.0f }), Is.EqualTo(1f).Within(Tolerance), "左右が逆でも正");
            Assert.That(Effects.HalfTrackWidth(new float[0], new[] { 1.0f }), Is.EqualTo(0f), "片側に転輪がない");
        }

        // ---- 転輪と回すだけの輪（FX-WHL-01） ----

        [Test]
        public void 輪は進んだ距離を半径で割った角度だけ回り小さい輪ほど速く回る()
        {
            Assert.That(Effects.AdvanceAngle(0f, 1f, 0.25f), Is.EqualTo(4f).Within(Tolerance));
            Assert.That(Effects.AdvanceAngle(0f, 1f, 0.5f), Is.EqualTo(2f).Within(Tolerance));
            Assert.That(Effects.AdvanceAngle(0f, 1f, 0.4f), Is.EqualTo(2.5f).Within(Tolerance), "回すだけの輪");
        }

        [Test]
        public void 輪の角度は1周で折り返し長く走っても同じ向きのまま()
        {
            float turn = 2f * Mathf.PI;
            Assert.That(Effects.AdvanceAngle(0f, -1f, 1f), Is.EqualTo(turn - 1f).Within(Tolerance), "後ろへ");
            Assert.That(Effects.AdvanceAngle(0f, 1000f * turn + 1f, 1f), Is.EqualTo(1f).Within(0.01f), "1000 周と 1 rad");
            float angle = 0f;
            for (int frame = 0; frame < 10000; frame++)
            {
                angle = Effects.AdvanceAngle(angle, 0.37f, 0.25f);
                Assert.That(angle, Is.GreaterThanOrEqualTo(0f).And.LessThan(turn));
            }
        }

        [Test]
        public void 転輪と回すだけの輪は初期の向きのままその側の軸のまわりに同じ側の距離で回る()
        {
            Transform small = Wheel(Tilted);
            Transform large = Wheel(Tilted);
            Transform extra = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { small, large };
            _effects.leftRoadWheelRadii = new[] { 0.25f, 0.5f };
            _effects.leftExtraWheels = new[] { extra };
            _effects.leftExtraWheelRadii = new[] { 0.4f };
            _effects.leftWheelAxis = TiltedAxis;
            Begin();
            Drive(1f, 0f);

            AssertRotation(small, Tilted * Quaternion.AngleAxis(4f * Mathf.Rad2Deg, TiltedAxis), "小さい転輪は 4 rad");
            AssertRotation(large, Tilted * Quaternion.AngleAxis(2f * Mathf.Rad2Deg, TiltedAxis), "大きい転輪は 2 rad");
            AssertRotation(extra, Tilted * Quaternion.AngleAxis(2.5f * Mathf.Rad2Deg, TiltedAxis), "回すだけの輪は 2.5 rad");
            AssertRotation(large, Quaternion.AngleAxis(2f * Mathf.Rad2Deg, Vector3.right) * Tilted, "ローカルの軸は車体の +X まわり");
        }

        [Test]
        public void 既定の軸では前進で輪の上端が前へ後退で後ろへ動く()
        {
            Transform wheel = Wheel(Quaternion.identity);
            _effects.rightRoadWheels = new[] { wheel };
            _effects.rightRoadWheelRadii = new[] { 0.5f };
            Begin();
            Drive(0.1f, 0f);
            Assert.That((wheel.localRotation * Vector3.up).z, Is.GreaterThan(0f), "前進");
            Drive(-0.2f, 0f);
            Assert.That((wheel.localRotation * Vector3.up).z, Is.LessThan(0f), "後退");
        }

        [Test]
        public void 反転した側だけ回る向きが逆になり反対側の輪と初期の向きと履帯の位相は変わらない()
        {
            Transform left = Wheel(Tilted);
            Transform right = Wheel(Tilted);
            SetRoadWheels(left, 0.5f, right, 0.5f);
            _effects.leftWheelAxis = TiltedAxis;
            _effects.rightWheelAxis = TiltedAxis;
            _effects.invertRightWheels = true;
            Begin();
            Drive(0.25f, 0f);

            AssertRotation(left, Tilted * Quaternion.AngleAxis(0.5f * Mathf.Rad2Deg, TiltedAxis), "反転しない側");
            AssertRotation(right, Tilted * Quaternion.AngleAxis(-0.5f * Mathf.Rad2Deg, TiltedAxis), "反転した側は逆");
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.25f).Within(Tolerance), "反転しない側の履帯の位相");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0.25f).Within(Tolerance), "反転した側も履帯の位相は前へ進む");

            _effects._ResetDriveDisplay();
            AssertRotation(left, Tilted, "初期の向きは回した後も変わらない");
            AssertRotation(right, Tilted, "初期の向きは回した後も変わらない（反転した側）");
        }

        [Test]
        public void 片側だけ進むと反対側の輪と位相は動かない()
        {
            Transform left = Wheel(Tilted);
            Transform right = Wheel(Tilted);
            SetRoadWheels(left, 0.5f, right, 0.5f);
            _effects.leftWheelAxis = TiltedAxis;
            _effects.rightWheelAxis = TiltedAxis;
            Begin();
            Drive(1f, 1f);

            Assert.That(_effects.rightSpeed, Is.EqualTo(0f), "v = ωb なら右は止まる");
            AssertRotation(left, Tilted * Quaternion.AngleAxis(4f * Mathf.Rad2Deg, TiltedAxis), "左は 2 m 進む");
            AssertRotation(right, Tilted, "右の輪");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0f), "右の位相");
        }

        [Test]
        public void 止まっている間は輪の角度を保つ()
        {
            Transform wheel = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { wheel };
            _effects.leftRoadWheelRadii = new[] { 0.25f };
            _effects.leftWheelAxis = TiltedAxis;
            Begin();
            Drive(0.3f, 0f);
            Quaternion moved = wheel.localRotation;
            for (int frame = 0; frame < 5; frame++)
            {
                Drive(0f, 0f);
                AssertRotation(wheel, moved, "止まっている");
                Drive(0.005f, 0f);
                AssertRotation(wheel, moved, "0.01 m/s 未満");
            }
        }

        [Test]
        public void 回すだけの輪を足しても左右の速さと転輪の回り方は変わらない()
        {
            Transform road = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { road };
            _effects.leftRoadWheelRadii = new[] { 0.5f };
            Begin();
            Drive(1f, 0.5f);
            float left = _effects.leftSpeed;
            float right = _effects.rightSpeed;
            Quaternion without = road.localRotation;

            road.localRotation = Tilted;
            var holder = new GameObject("Effects2");
            holder.transform.SetParent(_root.transform, false);
            _effects = holder.AddComponent<Effects>();
            _effects.root = _root.transform;
            _effects.halfTrackWidth = HalfWidth;
            _effects.animateRoadWheels = true;
            _effects.leftRoadWheels = new[] { road };
            _effects.leftRoadWheelRadii = new[] { 0.5f };
            _effects.leftExtraWheels = new[] { Wheel(Tilted), Wheel(Tilted) };
            _effects.leftExtraWheelRadii = new[] { 0.4f, 0.3f };
            _effects.rightExtraWheels = new[] { Wheel(Tilted) };
            _effects.rightExtraWheelRadii = new[] { 0.2f };
            Begin();
            Drive(1f, 0.5f);

            Assert.That(_effects.leftSpeed, Is.EqualTo(left), "左");
            Assert.That(_effects.rightSpeed, Is.EqualTo(right), "右");
            AssertRotation(road, without, "転輪");
        }

        /// <summary>動かすとゲーム用の物が動く階層。並びは、下の試験の games と同じ。</summary>
        public enum GamePart
        {
            Root,
            TurretParent,
            Turret,
            Barrel,
            Muzzle,
            Seat,
            SeatAnchor,
            PhysicsWheel,
            Hitbox
        }

        [Test]
        public void 輪にゲーム用の階層が指定されていたらその輪だけを動かさずほかの輪は動かす([Values] GamePart part, [Values(false, true)] bool extra)
        {
            Transform Child(string name, Transform parent)
            {
                Transform child = new GameObject(name).transform;
                child.SetParent(parent, false);
                return child;
            }

            Transform root = _root.transform;
            Transform turretParent = Child("Hull", root);
            Transform turret = Child("Turret", turretParent);
            Transform barrel = Child("Barrel", turret);
            Transform muzzle = Child("Muzzle", barrel);
            Transform anchor = Child("SeatAnchor", root);
            Transform physics = Child("PhysicsWheel", root);
            Transform hitbox = Child("Hitbox", root);
            hitbox.gameObject.AddComponent<YakimaTankHitbox>();
            var sync = Child("Sync", root).gameObject.AddComponent<YakimaTankVehicleSync>();
            sync.weapon = Child("Weapon", root).gameObject.AddComponent<YakimaTankWeaponSync>();
            sync.weapon.turret = turret;
            sync.weapon.barrel = barrel;
            sync.weapon.muzzle = muzzle;
            sync.seat = Child("Seat", root).gameObject.AddComponent<YakimaTankSeat>();
            sync.seat.seatAnchor = anchor;
            sync.physicsColliders = new Collider[] { null, physics.gameObject.AddComponent<BoxCollider>() };
            Transform[] games = { root, turretParent, turret, barrel, muzzle, sync.seat.transform, anchor, physics, hitbox };
            Transform wrong = games[(int)part];

            // 砲塔の子孫の輪は、動かしてもゲーム用の階層へ伝わらないので、外さない。
            Transform road = Wheel(Tilted);
            road.SetParent(turret, false);
            _effects.vehicleSync = sync;
            _effects.suspensionDistance = 0.2f;
            _effects.leftRoadWheels = extra ? new[] { road } : new[] { wrong, road };
            _effects.leftRoadWheelRadii = new[] { 0.5f, 0.5f };
            _effects.leftExtraWheels = extra ? new[] { wrong } : new Transform[0];
            _effects.leftExtraWheelRadii = new[] { 0.5f };

            LogAssert.Expect(LogType.Error, new Regex("ゲーム用の階層.*" + wrong.name));
            Begin();
            Drive(0.3f, 0f);
            _effects._UpdateRoadWheelPositions(0.1f, 0f);
            _effects._ResetDriveDisplay();
            Drive(0f, 0f);
            Drive(0.3f, 0f);

            Assert.That(Quaternion.Angle(road.localRotation, Tilted), Is.GreaterThan(1f), "正しい輪まで止めた");
            foreach (Transform game in games)
            {
                Assert.That(game.localRotation, Is.EqualTo(Quaternion.identity), game.name + " が回った");
                Assert.That(game.localPosition, Is.EqualTo(Vector3.zero), game.name + " が動いた");
            }

            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void 転輪を回すを切ると輪を初期の向きに戻し履帯の位相は進め続ける()
        {
            Transform road = Wheel(Tilted);
            Transform extra = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { road };
            _effects.leftRoadWheelRadii = new[] { 0.5f };
            _effects.leftExtraWheels = new[] { extra };
            _effects.leftExtraWheelRadii = new[] { 0.4f };
            Begin();
            Drive(0.3f, 0f);
            Assert.That(Quaternion.Angle(road.localRotation, Tilted), Is.GreaterThan(1f), "回っている");

            _effects.animateRoadWheels = false;
            Drive(0.3f, 0f);
            AssertRotation(road, Tilted, "転輪");
            AssertRotation(extra, Tilted, "回すだけの輪");
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.6f).Within(Tolerance), "履帯の位相");

            Drive(0.3f, 0f);
            AssertRotation(road, Tilted, "切っている間は回さない");

            _effects.animateRoadWheels = true;
            Drive(0.3f, 0f);
            AssertRotation(road, Tilted * Quaternion.AngleAxis(0.6f * Mathf.Rad2Deg, Vector3.right), "入れ直すと初期の向きから回す");
        }

        [Test]
        public void 走行表示の初期化で輪を初期の向きに位相を0に戻し次のフレームは距離を加えない()
        {
            Transform wheel = Wheel(Tilted);
            _effects.rightRoadWheels = new[] { wheel };
            _effects.rightRoadWheelRadii = new[] { 0.5f };
            Begin();
            Drive(0.3f, 0f);

            _effects._ResetDriveDisplay();
            AssertRotation(wheel, Tilted, "初期の向き");
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0f), "左の位相");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0f), "右の位相");

            Drive(0.3f, 0f);
            AssertRotation(wheel, Tilted, "初期化の次のフレーム");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0f), "初期化の次のフレームの位相");
            Assert.That(_effects.rightSpeed, Is.EqualTo(0.3f).Within(Tolerance), "速さは求める");

            Drive(0.3f, 0f);
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0.3f).Within(Tolerance), "その次から進む");
        }

        [Test]
        public void 半径が使えない輪と参照のない輪だけを休ませほかの輪は回す()
        {
            Transform zero = Wheel(Tilted);
            Transform negative = Wheel(Tilted);
            Transform nan = Wheel(Tilted);
            Transform infinite = Wheel(Tilted);
            Transform missing = Wheel(Tilted);
            Transform good = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { zero, negative, null, nan, infinite, good, missing };
            _effects.leftRoadWheelRadii = new[] { 0f, -0.5f, 0.5f, float.NaN, float.PositiveInfinity, 0.5f };
            Begin();
            Drive(1f, 0f);

            AssertRotation(zero, Tilted, "半径 0");
            AssertRotation(negative, Tilted, "負の半径");
            AssertRotation(nan, Tilted, "半径 NaN");
            AssertRotation(infinite, Tilted, "半径が無限大");
            AssertRotation(missing, Tilted, "半径がない");
            AssertRotation(good, Tilted * Quaternion.AngleAxis(2f * Mathf.Rad2Deg, Vector3.right), "使える輪");
        }

        [Test]
        public void 軸が使えない側は輪を回さず軸の長さは回る角度に関わらない()
        {
            Transform left = Wheel(Tilted);
            Transform right = Wheel(Tilted);
            SetRoadWheels(left, 0.5f, right, 0.5f);
            _effects.leftWheelAxis = Vector3.zero;
            _effects.rightWheelAxis = TiltedAxis * 3f;
            Begin();
            Drive(1f, 0f);
            AssertRotation(left, Tilted, "長さ 0 の軸");
            AssertRotation(right, Tilted * Quaternion.AngleAxis(2f * Mathf.Rad2Deg, TiltedAxis), "長さ 3 の軸は正規化する");

            _effects.leftWheelAxis = new Vector3(float.NaN, 0f, 0f);
            Drive(1f, 0f);
            AssertRotation(left, Tilted, "NaN の軸");
            Assert.That(Effects.WheelRotation(Tilted, new Vector3(float.PositiveInfinity, 0f, 0f), 1f, false), Is.EqualTo(Tilted), "無限大の軸");
        }

        // ---- 履帯の位相（FX-TRK-01） ----

        [Test]
        public void 履帯の位相は距離を周期で割って進め0と1の間に折り返し止まっている間は保つ()
        {
            float phase = Effects.AdvancePhase(0.1f, -0.2f, 1f);
            Assert.That(phase, Is.EqualTo(0.9f).Within(Tolerance), "0 をまたいで後ろへ");
            for (int frame = 0; frame < 5; frame++)
            {
                phase = Effects.AdvancePhase(phase, 0f, 1f);
                Assert.That(phase, Is.EqualTo(0.9f).Within(Tolerance), "止まっている");
            }

            Begin();
            _effects.leftTrackPhase = 0.1f;
            Drive(-0.2f, 0f);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.9f).Within(Tolerance), "演出の Udon でも");
            Drive(0f, 0f);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.9f).Within(Tolerance), "演出の Udon でも止まっている間は保つ");
        }

        [Test]
        public void 位相は周期の境目をまたいでも0以上1未満()
        {
            Assert.That(Effects.AdvancePhase(0.9f, 0.1f, 1f), Is.GreaterThanOrEqualTo(0f).And.LessThan(1f), "ちょうど 1 周");
            Assert.That(Effects.AdvancePhase(0f, -1e-9f, 1f), Is.GreaterThanOrEqualTo(0f).And.LessThan(1f), "0 のわずかに手前");
            Assert.That(Effects.AdvancePhase(0.25f, 10.5f, 1f), Is.EqualTo(0.75f).Within(Tolerance), "何周も");
        }

        [Test]
        public void 周期が長い側ほど同じ距離で位相の進みが小さい()
        {
            _effects.leftTrackCycleMeters = 1f;
            _effects.rightTrackCycleMeters = 2f;
            Begin();
            Drive(0.5f, 0f);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.5f).Within(Tolerance), "C = 1 m");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0.25f).Within(Tolerance), "C = 2 m");
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void 周期が正の有限でない側は位相を止めほかの側は進む(float cycle)
        {
            _effects.leftTrackCycleMeters = cycle;
            _effects.rightTrackCycleMeters = 1f;
            Begin();
            _effects.leftTrackPhase = 0.3f;
            Drive(0.5f, 0f);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.3f), "止めた側");
            Assert.That(_effects.rightTrackPhase, Is.EqualTo(0.5f).Within(Tolerance), "ほかの側");
            Assert.That(_effects.leftSpeed, Is.EqualTo(0.5f).Within(Tolerance), "速さは求める");
        }

        // ---- 履帯の表示（FX-TRK-01・FX-OPT-01、#14 T7） ----

        [TestCase(0, 0f)]
        [TestCase(1, 0.5f)]
        [TestCase(1, 1f)]
        public void クリップを使える側には0以上1以下の位相を入れる(int layer, float phase)
        {
            Assert.That(Effects.ShouldShowTrack(layer, phase), Is.True);
        }

        [TestCase(-1, 0.5f)]
        [TestCase(-2, 0f)]
        public void クリップを使えない側にはどの位相も入れない(int layer, float phase)
        {
            Assert.That(Effects.ShouldShowTrack(layer, phase), Is.False);
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(-0.01f)]
        [TestCase(1.01f)]
        public void 位相が0以上1以下でなければクリップを使える側にも入れない(float phase)
        {
            Assert.That(Effects.ShouldShowTrack(0, phase), Is.False);
        }

        [Test]
        public void 表示用のAnimatorを生成が渡さなければ左右とも使わないことにする()
        {
            var fresh = new GameObject("Fresh").AddComponent<Effects>();
            try
            {
                Assert.That(fresh.trackAnimator, Is.Null);
                Assert.That(fresh.leftTrackLayer, Is.EqualTo(-1), "左");
                Assert.That(fresh.rightTrackLayer, Is.EqualTo(-1), "右");
            }
            finally
            {
                Object.DestroyImmediate(fresh.gameObject);
            }
        }

        [Test]
        public void 距離が有限でなければ位相も角度も変えない()
        {
            Assert.That(Effects.AdvancePhase(0.3f, float.NaN, 1f), Is.EqualTo(0.3f));
            Assert.That(Effects.AdvancePhase(0.3f, float.PositiveInfinity, 1f), Is.EqualTo(0.3f));
            Assert.That(Effects.AdvanceAngle(1.5f, float.NaN, 0.5f), Is.EqualTo(1.5f));
            Assert.That(Effects.AdvanceAngle(1.5f, float.NegativeInfinity, 0.5f), Is.EqualTo(1.5f));
        }

        // ---- 1 フレームで進める時間の上限 ----

        [Test]
        public void フレームで進める秒数は0点1秒で止め短いフレームはそのまま()
        {
            Assert.That(Effects.MaxFrameSeconds, Is.EqualTo(0.1f), "上限");
            Assert.That(Effects.FrameSeconds(5f), Is.EqualTo(0.1f), "長いフレーム");
            Assert.That(Effects.FrameSeconds(0.1f), Is.EqualTo(0.1f), "上限ちょうど");
            Assert.That(Effects.FrameSeconds(1f / 60f), Is.EqualTo(1f / 60f), "通常のフレーム");
        }

        [Test]
        public void 長いフレームでも1フレームの進みは上限の秒数分で止まり次のフレームで取り戻さない()
        {
            Transform wheel = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { wheel };
            _effects.leftRoadWheelRadii = new[] { 0.5f };
            _effects.leftWheelAxis = TiltedAxis;
            Begin();

            DriveFrame(2f, 5f);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.2f).Within(Tolerance), "5 秒のフレームでも 0.1 秒分の 0.2 m");
            AssertRotation(wheel, Tilted * Quaternion.AngleAxis(0.4f * Mathf.Rad2Deg, TiltedAxis), "輪も 0.2 m 分の 0.4 rad");

            DriveFrame(2f, 0.05f);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.3f).Within(Tolerance), "次の 0.05 秒のフレームは 0.1 m だけ");
            AssertRotation(wheel, Tilted * Quaternion.AngleAxis(0.6f * Mathf.Rad2Deg, TiltedAxis), "輪も 0.1 m 分だけ足す");
        }

        // ---- エンジン音（FX-ENG-01） ----

        [TestCase(0f, 0f, 0f)]
        [TestCase(2f, 2f, 0.5f)]
        [TestCase(-2f, -2f, 0.5f)]
        [TestCase(2f, -2f, 0.5f)]
        [TestCase(-2f, 2f, 0.5f)]
        [TestCase(4f, 0f, 0.5f)]
        [TestCase(0f, -4f, 0.5f)]
        [TestCase(4f, 4f, 1f)]
        [TestCase(8f, 8f, 1f)]
        [TestCase(-6f, 0f, 0.75f)]
        [TestCase(12f, -2f, 1f)]
        public void エンジンの負荷は左右の速さの大きさの平均を全負荷の速さで割り0から1に収めるので前進と後退と超信地旋回で同じになる(float left, float right, float load)
        {
            Assert.That(Effects.EngineLoadTarget(left, right, 4f), Is.EqualTo(load).Within(Tolerance));
        }

        [TestCase(800f, 0f)]
        [TestCase(2000f, 0.5f)]
        [TestCase(3200f, 1f)]
        [TestCase(0f, 0f)]
        [TestCase(4000f, 1f)]
        [TestCase(float.NaN, 0f)]
        public void 表示用回転数から負荷へ戻すと800で0で3200で1になる(float rpm, float load)
        {
            Assert.That(Effects.EngineLoadFromRpm(rpm), Is.EqualTo(load).Within(Tolerance));
        }

        [Test]
        public void 使える回転数があれば速さがなくても負荷が上がり使えなければ速度由来へ戻る()
        {
            AttachEngine();
            _effects.engineResponseSeconds = 0f;
            _effects.presentationEngineRpmValid = true;
            _effects.presentationEngineRpm = 3200f;
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "乗った最初はアイドル");
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.EqualTo(1f), "踏み始めは回転数で上がる");

            _effects.presentationEngineRpmValid = false;
            _effects.presentationEngineRpm = 0f;
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "拡張値が壊れたら速度由来（速さ0）へ戻し前の回転数を残さない");
            RunEngine(4f, 4f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.EqualTo(1f), "速度由来でも上がる");
        }

        [TestCase(0f)]
        [TestCase(-4f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void 全負荷の速さが正の有限でなければエンジンの負荷は0(float fullLoadSpeed)
        {
            Assert.That(Effects.EngineLoadTarget(4f, 4f, fullLoadSpeed), Is.EqualTo(0f));
        }

        [TestCase(0f, 0f, 0.8f, 0.2f)]
        [TestCase(2f, 2f, 1.1f, 0.5f)]
        [TestCase(-2f, -2f, 1.1f, 0.5f)]
        [TestCase(2f, -2f, 1.1f, 0.5f)]
        [TestCase(4f, 0f, 1.1f, 0.5f)]
        [TestCase(4f, 4f, 1.4f, 0.8f)]
        [TestCase(10f, 10f, 1.4f, 0.8f)]
        public void 運転手がいて同じ速さが続くと音の高さと大きさはSPECの表の定常の値になる(float left, float right, float pitch, float volume)
        {
            AttachEngine();
            for (int frame = 0; frame < 200; frame++)
            {
                RunEngine(left, right, true, 0.05f);
            }

            Assert.That(_effects.enginePitch, Is.EqualTo(pitch).Within(Tolerance), "高さ");
            Assert.That(_effects.engineVolume, Is.EqualTo(volume).Within(Tolerance), "大きさ");
            Assert.That(_source.pitch, Is.EqualTo(pitch).Within(Tolerance), "音源の高さ");
            Assert.That(_source.volume, Is.EqualTo(volume).Within(Tolerance), "音源の大きさ");
        }

        [Test]
        public void 負荷は時定数で目標へ近づき行き過ぎず単調でフレームの分け方を変えても同じ()
        {
            const float tau = 0.15f;
            Assert.That(Effects.SmoothLoad(0f, 1f, tau, tau), Is.EqualTo(1f - Mathf.Exp(-1f)).Within(Tolerance), "τ 秒で 1 − 1/e");

            float load = 0f;
            for (int frame = 0; frame < 100; frame++)
            {
                float next = Effects.SmoothLoad(load, 1f, 0.01f, tau);
                Assert.That(next, Is.GreaterThanOrEqualTo(load), "上がるときは単調");
                Assert.That(next, Is.LessThanOrEqualTo(1f), "行き過ぎない");
                load = next;
            }

            for (int frame = 0; frame < 100; frame++)
            {
                float next = Effects.SmoothLoad(load, 0.2f, 0.01f, tau);
                Assert.That(next, Is.LessThanOrEqualTo(load), "下がるときも単調");
                Assert.That(next, Is.GreaterThanOrEqualTo(0.2f), "下がるときも行き過ぎない");
                load = next;
            }

            float once = Effects.SmoothLoad(0.1f, 0.9f, 0.3f, tau);
            foreach (int frames in new[] { 3, 7, 30 })
            {
                float split = 0.1f;
                for (int frame = 0; frame < frames; frame++)
                {
                    split = Effects.SmoothLoad(split, 0.9f, 0.3f / frames, tau);
                }

                Assert.That(split, Is.EqualTo(once).Within(Tolerance), frames + " フレームに分けた 0.3 秒");
            }
        }

        [Test]
        public void 時定数が0なら負荷はすぐに目標になり降りるとすぐに音量を0にする()
        {
            Assert.That(Effects.SmoothLoad(0f, 0.7f, 0.001f, 0f), Is.EqualTo(0.7f));
            Assert.That(Effects.FadeVolume(0.5f, 0.001f, 0f), Is.EqualTo(0f));

            AttachEngine();
            _effects.engineResponseSeconds = 0f;
            RunEngine(0f, 0f, true, 0.05f);
            RunEngine(4f, 4f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.EqualTo(1f), "乗った後の最初の変化ですぐに全負荷");
            RunEngine(4f, 4f, false, 0.05f);
            Assert.That(_effects.engineRunning, Is.False, "降りたらすぐに止める");
        }

        [Test]
        public void 運転手が降りると音の高さを保ったまま音量だけが時定数で下がり0点01未満で止める()
        {
            const float tau = 0.15f;
            Assert.That(Effects.FadeVolume(0.8f, tau, tau), Is.EqualTo(0.8f * Mathf.Exp(-1f)).Within(Tolerance), "τ 秒で 1/e 倍");

            AttachEngine();
            for (int frame = 0; frame < 100; frame++)
            {
                RunEngine(4f, 4f, true, 0.05f);
            }

            Assert.That(_effects.engineVolume, Is.EqualTo(0.8f).Within(Tolerance), "全負荷（判定にならない）");
            RunEngine(4f, 4f, false, tau);
            Assert.That(_effects.engineRunning, Is.True, "下げている間は鳴らす");
            Assert.That(_effects.engineVolume, Is.EqualTo(0.8f * Mathf.Exp(-1f)).Within(Tolerance), "τ 秒で 1/e 倍");
            Assert.That(_effects.enginePitch, Is.EqualTo(1.4f).Within(Tolerance), "高さは保つ");
            Assert.That(_source.volume, Is.EqualTo(_effects.engineVolume).Within(Tolerance), "音源の大きさ");
            Assert.That(_source.pitch, Is.EqualTo(1.4f).Within(Tolerance), "音源の高さは保つ");

            float last = _effects.engineVolume;
            int frames = 0;
            while (_effects.engineRunning && frames < 1000)
            {
                Assert.That(_effects.engineVolume, Is.GreaterThanOrEqualTo(Effects.EngineStopVolume), "0.01 未満のまま鳴らさない");
                RunEngine(4f, 4f, false, 0.01f);
                Assert.That(_effects.engineVolume, Is.LessThanOrEqualTo(last), "下がり続ける");
                last = _effects.engineVolume;
                frames++;
            }

            Assert.That(_effects.engineRunning, Is.False, "止まらない");
            float expected = 0.8f * Mathf.Exp(-1f) * Mathf.Exp(-frames * 0.01f / tau);
            Assert.That(expected, Is.LessThan(Effects.EngineStopVolume), "止めた時点で 0.01 未満");
            Assert.That(0.8f * Mathf.Exp(-1f) * Mathf.Exp(-(frames - 1) * 0.01f / tau), Is.GreaterThanOrEqualTo(Effects.EngineStopVolume), "0.01 未満になった最初のフレームで止める");
        }

        [Test]
        public void 運転手が乗り直すと速さがあっても負荷0のアイドルから鳴らし次のフレームから負荷を上げる()
        {
            AttachEngine();
            for (int frame = 0; frame < 100; frame++)
            {
                RunEngine(4f, 4f, true, 0.05f);
            }

            RunEngine(4f, 4f, false, 0.05f);
            Assert.That(_effects.engineRunning, Is.True, "音量を下げている途中（判定にならない）");

            RunEngine(4f, 4f, true, 0.05f);
            Assert.That(_effects.engineRunning, Is.True);
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "下げている途中で乗り直してもアイドルから");
            Assert.That(_effects.enginePitch, Is.EqualTo(0.8f).Within(Tolerance));
            Assert.That(_effects.engineVolume, Is.EqualTo(0.2f).Within(Tolerance));

            for (int frame = 0; frame < 100; frame++)
            {
                RunEngine(0f, 0f, false, 0.05f);
            }

            Assert.That(_effects.engineRunning, Is.False, "止まった（判定にならない）");
            RunEngine(4f, 4f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "止まった後に乗ってもアイドルから");
            Assert.That(_effects.enginePitch, Is.EqualTo(0.8f).Within(Tolerance));
            RunEngine(4f, 4f, true, 0.05f);
            Assert.That(_effects.engineLoad, Is.GreaterThan(0f), "次のフレームから負荷を上げる");
        }

        [Test]
        public void 運転手がいない間はエンジン音を鳴らさない()
        {
            AttachEngine();
            for (int frame = 0; frame < 10; frame++)
            {
                RunEngine(4f, 4f, false, 0.05f);
                Assert.That(_effects.engineRunning, Is.False);
            }
        }

        [Test]
        public void 音源かクリップがないか数値が使えなければエンジン音を休ませる()
        {
            AttachEngine();
            _effects.engineSource = null;
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineRunning, Is.False, "音源がない");

            AttachEngine();
            _source.clip = null;
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineRunning, Is.False, "クリップがない");

            _source.clip = _clip;
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineRunning, Is.True, "クリップを入れると鳴らす（判定にならない）");
            _effects.engineIdlePitch = 0f;
            RunEngine(0f, 0f, true, 0.05f);
            Assert.That(_effects.engineRunning, Is.False, "鳴っている間に数値が使えなくなるとすぐに止める");
        }

        [TestCase(4f, 0.8f, 1.4f, 0.2f, 0.8f, 0.15f, true)]
        [TestCase(4f, 1.4f, 1.4f, 0.8f, 0.8f, 0f, true)]
        [TestCase(4f, 0.8f, 3f, 0f, 1f, 0.15f, true)]
        [TestCase(0f, 0.8f, 1.4f, 0.2f, 0.8f, 0.15f, false)]
        [TestCase(float.PositiveInfinity, 0.8f, 1.4f, 0.2f, 0.8f, 0.15f, false)]
        [TestCase(4f, 0f, 1.4f, 0.2f, 0.8f, 0.15f, false)]
        [TestCase(4f, 1.5f, 1.4f, 0.2f, 0.8f, 0.15f, false)]
        [TestCase(4f, 0.8f, 3.1f, 0.2f, 0.8f, 0.15f, false)]
        [TestCase(4f, 0.8f, 1.4f, -0.1f, 0.8f, 0.15f, false)]
        [TestCase(4f, 0.8f, 1.4f, 0.9f, 0.8f, 0.15f, false)]
        [TestCase(4f, 0.8f, 1.4f, 0.2f, 1.1f, 0.15f, false)]
        [TestCase(4f, 0.8f, 1.4f, 0.2f, 0.8f, -0.1f, false)]
        [TestCase(4f, 0.8f, 1.4f, 0.2f, 0.8f, float.NaN, false)]
        [TestCase(4f, float.NaN, 1.4f, 0.2f, 0.8f, 0.15f, false)]
        public void エンジン音の数値はSPECの入力値の範囲のときだけ使う(float fullLoadSpeed, float idlePitch, float fullPitch, float idleVolume, float fullVolume, float tau, bool usable)
        {
            Assert.That(Effects.EngineValuesUsable(fullLoadSpeed, idlePitch, fullPitch, idleVolume, fullVolume, tau), Is.EqualTo(usable));
        }

        // ---- 生存の状態（FX-LIF-01） ----

        [Test]
        public void 破壊されている間は速さがあっても輪と位相を止めて音をすぐに止め戻った最初のフレームは距離を加えない()
        {
            Transform wheel = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { wheel };
            _effects.leftRoadWheelRadii = new[] { 0.5f };
            AttachEngine();
            YakimaTankLife life = AttachLife();
            Begin();
            Step(0.3f, true);
            Assert.That(_effects.engineRunning, Is.True, "鳴っている（判定にならない）");
            Quaternion moved = wheel.localRotation;
            float phase = _effects.leftTrackPhase;

            life.health = 0;
            Step(0.3f, true);
            Assert.That(_effects.lifeDestroyed, Is.True);
            Assert.That(_effects.engineRunning, Is.False, "運転手がいても破壊されたらすぐに止める");
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "負荷を捨てる");
            for (int frame = 0; frame < 3; frame++)
            {
                Step(0.3f, true);
                AssertRotation(wheel, moved, "輪の角度を保つ");
                Assert.That(_effects.leftTrackPhase, Is.EqualTo(phase), "位相を保つ（0 に飛ばさない）");
                Assert.That(_effects.engineRunning, Is.False, "破壊中は鳴らさない");
            }

            life.health = 50;
            Step(0.3f, true);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(phase), "戻った最初のフレームは距離を加えない");
            AssertRotation(wheel, moved, "戻った最初のフレームは輪を回さない");
            Assert.That(_effects.engineRunning, Is.True, "運転手がいれば鳴らす");
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "アイドルから");
            Step(0.3f, true);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(phase + 0.3f).Within(Tolerance), "その次から進む");
        }

        [Test]
        public void 生存の世代が変わったときだけ走行表示を1回初期化し同じ世代の読み直しと被弾では初期化しない()
        {
            Transform wheel = Wheel(Tilted);
            _effects.leftRoadWheels = new[] { wheel };
            _effects.leftRoadWheelRadii = new[] { 0.5f };
            AttachEngine();
            YakimaTankLife life = AttachLife();
            Begin();
            Step(0.3f, true);
            Step(0.3f, true);
            float phase = _effects.leftTrackPhase;
            Quaternion moved = wheel.localRotation;
            Assert.That(phase, Is.EqualTo(0.6f).Within(Tolerance), "進んだ（判定にならない）");

            life.health = 40;
            _effects._ApplyLife();
            _effects._ApplyLife();
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(phase), "同じ世代では位相を戻さない");
            AssertRotation(wheel, moved, "同じ世代では輪を戻さない");
            Assert.That(_effects.engineLoad, Is.GreaterThan(0f), "同じ世代では負荷を戻さない");
            Step(0f, true);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(phase), "毎フレームの監視でも同じ世代では位相を戻さない");

            life.respawnGeneration = 1;
            _effects._ApplyLife();
            Assert.That(_effects.lifeGeneration, Is.EqualTo(1));
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0f), "新しい世代で位相を 0 に");
            AssertRotation(wheel, Tilted, "新しい世代で輪を初期の向きに");
            Assert.That(_effects.engineLoad, Is.EqualTo(0f), "新しい世代で負荷をアイドルに");

            Step(0.3f, true);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0f), "初期化の次のフレームは距離を加えない");
            Step(0.3f, true);
            Step(0.3f, true);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.6f).Within(Tolerance), "通知の後の毎フレームの監視で同じ世代をもう一度初期化しない");
        }

        [Test]
        public void 新しい世代の走行表示の初期化では鳴っているエンジン音を止めずに負荷だけをアイドルに戻す()
        {
            AttachEngine();
            YakimaTankLife life = AttachLife();
            Begin();
            for (int frame = 0; frame < 5; frame++)
            {
                Step(4f, true);
            }

            Assert.That(_effects.engineLoad, Is.GreaterThan(0.5f), "負荷が上がった（判定にならない）");
            life.respawnGeneration = 1;
            Step(0f, true);
            Assert.That(_effects.engineRunning, Is.True, "止めない");
            Assert.That(_effects.engineLoad, Is.EqualTo(0f).Within(Tolerance), "負荷はアイドルへ");
            Assert.That(_effects.enginePitch, Is.EqualTo(0.8f).Within(Tolerance));
        }

        [Test]
        public void 生存の状態がなければ健在として走行表示を進める()
        {
            Begin();
            Step(0.3f, false);
            Assert.That(_effects.lifeDestroyed, Is.False);
            Assert.That(_effects.leftTrackPhase, Is.EqualTo(0.3f).Within(Tolerance));
        }

        // ---- 破壊の表示（#15 の FX-DST-01・FX-DST-02・FX-RST-01、SPEC 1.4 の表） ----

        /// <summary>
        /// 生存の状態の基準ができる前と後で、SPEC 1.4 の表の各行を順に入れる。撃破は、各段の前に無効にしておき、その段で有効になったかで出したかを見る
        /// （EditMode では OnEnable が呼ばれないので、無効 → 有効の回数は数えられない）。煙は、段をまたいで有効のままかを見る。
        /// </summary>
        [Test]
        public void 破壊の表示は生存の状態の基準の後で同じ世代の健在から破壊を読んだときだけ撃破を出し煙はHPが0の間だけ有効にする()
        {
            YakimaTankLife life = AttachLife(based: false);
            GameObject smoke = EffectChild("DestroyedEffect");
            GameObject burst = EffectChild("DestroyedBurst");
            _effects.destroyedEffect = smoke;
            _effects.destroyedBurst = burst;

            void Expect(string step, int health, int generation, bool smokeOn, bool burstShown, int resets)
            {
                life.health = health;
                life.respawnGeneration = generation;
                burst.SetActive(false);
                _effects._ApplyLife();
                _effects._ApplyLife();
                Assert.That(smoke.activeSelf, Is.EqualTo(smokeOn), step + "：煙");
                Assert.That(burst.activeSelf, Is.EqualTo(burstShown), step + "：撃破");
                Assert.That(_effects.driveResets, Is.EqualTo(resets), step + "：走行表示を初期化した回数（累計）");
            }

            // 基準の前（Start の前・非オーナーが受ける前）は、仮の HP も破壊も読まない。
            Expect("基準の前に健在", 100, 0, false, false, 0);
            Expect("基準の前に HP 0", 0, 0, false, false, 0);
            Assert.That(_effects.lifeDestroyed, Is.False, "基準の前の破壊を読んだ");

            life.presentationRequests = 1;
            Expect("初回が世代 3 で HP 0", 0, 3, true, false, 1);
            Expect("同じ世代で HP 0 → HP 0", 0, 3, true, false, 1);
            Expect("新しい世代で健在", 100, 4, false, false, 2);
            Expect("同じ世代で被弾", 40, 4, false, false, 2);
            Expect("同じ世代で健在 → HP 0", 0, 4, true, true, 2);
            Expect("破壊の間に読み直す", 0, 4, true, false, 2);
            Expect("健在を見ずに次の世代を HP 0 で受ける", 0, 5, true, false, 3);
            Expect("健在から健在へのリセット", 100, 6, false, false, 4);
            Expect("健在から健在へのリセットの重複", 100, 6, false, false, 4);
            Expect("リセットの後の同じ世代で健在 → HP 0", 0, 6, true, true, 4);
        }

        [Test]
        public void 破壊の表示の素材がなくても破壊と復活で走行表示とエンジン音の扱いは変わらない()
        {
            AttachEngine();
            YakimaTankLife life = AttachLife();
            Begin();
            Step(0.3f, true);
            Assert.That(_effects.engineRunning, Is.True, "鳴っている（判定にならない）");

            life.health = 0;
            _effects._ApplyLife();
            Assert.That(_effects.lifeDestroyed, Is.True);
            Assert.That(_effects.engineRunning, Is.False, "破壊でエンジン音を止める");

            life.health = 100;
            life.respawnGeneration = 1;
            _effects._ApplyLife();
            Assert.That(_effects.lifeDestroyed, Is.False);
            Assert.That(_effects.driveResets, Is.EqualTo(2), "最初と復活の 2 回");
            Step(0.3f, true);
            Assert.That(_effects.engineRunning, Is.True, "復活の後に運転手がいれば鳴らす");
        }

        // ---- 着弾の向き（#15 の FX-IMP-01） ----

        [Test]
        public void 着弾の上は法線の向きで法線が使えなければワールドの上()
        {
            Assert.That(Effects.ImpactUp(new Vector3(0f, 0f, -3f)), Is.EqualTo(new Vector3(0f, 0f, -1f)), "長さ 3 の法線は長さ 1 の同じ向き");
            var slanted = new Vector3(1f, 1f, 0f);
            Assert.That(Vector3.Distance(Effects.ImpactUp(slanted), slanted.normalized), Is.LessThan(1e-6f), "斜めの法線");
            Assert.That(Effects.ImpactUp(Vector3.zero), Is.EqualTo(Vector3.up), "長さ 0");
            Assert.That(Effects.ImpactUp(new Vector3(1e-7f, 0f, 0f)), Is.EqualTo(Vector3.up), "長さが 0 に近い");
            Assert.That(Effects.ImpactUp(new Vector3(float.NaN, 1f, 0f)), Is.EqualTo(Vector3.up), "NaN");
            Assert.That(Effects.ImpactUp(new Vector3(0f, float.PositiveInfinity, 0f)), Is.EqualTo(Vector3.up), "無限大");
        }

        // ---- 表示が読む値（3A-2） ----

        [Test]
        public void 表示は読んだ表示用速度と角速度と運転手の有無を控え入力の値を書き換えない()
        {
            Begin();
            var velocity = new Vector3(1f, 2f, 3f);
            var angularVelocity = new Vector3(0.1f, 0.2f, 0.3f);
            _effects._Step(velocity, angularVelocity, true, 0.5f);
            Assert.That(_effects.presentationVelocity, Is.EqualTo(velocity));
            Assert.That(_effects.presentationAngularVelocity, Is.EqualTo(angularVelocity));
            Assert.That(_effects.presentationDriven, Is.True);
            _effects._Step(Vector3.zero, Vector3.zero, false, 0.5f);
            Assert.That(_effects.presentationVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(_effects.presentationDriven, Is.False);
        }

        // ---- 同期しない（FX-DRV-01） ----

        [Test]
        public void 演出のUdonは同期の方式がNoneで同期変数を持たない()
        {
            var mode = typeof(Effects).GetCustomAttribute<UdonBehaviourSyncModeAttribute>();
            Assert.That(mode, Is.Not.Null);
            Assert.That(mode.behaviourSyncMode, Is.EqualTo(BehaviourSyncMode.None));
            foreach (FieldInfo field in typeof(Effects).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                Assert.That(field.GetCustomAttribute<UdonSyncedAttribute>(), Is.Null, field.Name);
            }
        }

        // ---- 補助 ----

        /// <summary>Start と同じく生存の状態を読んで初期化し、距離を加えない最初のフレームを済ませる。</summary>

        // ---- 表示輪の上下（#41 段階1） ----

        [TestCase(0.1f, 0.1f)]
        [TestCase(1f, 0.2f)]
        [TestCase(-1f, -0.2f)]
        [TestCase(float.NaN, 0f)]
        public void 所有側の上下の差はストローク内に収まる(float measured, float expected)
        {
            // L=0.4、targetPosition=0.5 なら x0=0.2、差の範囲は [-0.2, 0.2]。
            Assert.That(Effects.OwnerWheelOffset(measured, 0.4f, 0.5f), Is.EqualTo(expected).Within(Tolerance));
        }

        [TestCase(0.5f, 0f)]
        [TestCase(0.7f, -0.2f)]
        [TestCase(0.3f, 0.2f)]
        [TestCase(2f, -0.2f)]
        public void 観戦側の上下の差は照会の距離から伸びを求めて基準との差にする(float distance, float expected)
        {
            // 半径 0.3、L=0.4、x0=0.2。距離 0.5 で伸び 0.2（基準）、0.7 で全伸び、0.3 で全圧縮。
            Assert.That(Effects.SpectatorWheelOffset(distance, 0.3f, 0.4f, 0.5f), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void 地面の法線は斜面まで使えて壁面は使えない()
        {
            Assert.That(Effects.GroundNormalUsable(Vector3.up, Vector3.up), Is.True);
            Assert.That(Effects.GroundNormalUsable(new Vector3(0f, 1f, 1f), Vector3.up), Is.True, "45°の斜面");
            Assert.That(Effects.GroundNormalUsable(Vector3.forward, Vector3.up), Is.False, "壁面");
            Assert.That(Effects.GroundNormalUsable(Vector3.zero, Vector3.up), Is.False);
        }

        [Test]
        public void 上下の差は時定数で目標へ近づき現在値に積まない()
        {
            float once = Effects.SmoothOffset(0f, 0.2f, 0.05f, Effects.WheelOffsetResponseSeconds);
            Assert.That(once, Is.EqualTo(0.2f * (1f - Mathf.Exp(-1f))).Within(Tolerance));
            Assert.That(Effects.SmoothOffset(once, 0.2f, 10f, Effects.WheelOffsetResponseSeconds), Is.EqualTo(0.2f).Within(Tolerance));
            Assert.That(Effects.SmoothOffset(0.2f, 0f, 0f, Effects.WheelOffsetResponseSeconds), Is.EqualTo(0.2f).Within(Tolerance), "時間が進まなければ変えない");
        }

        [Test]
        public void 表示輪の位置は回転と縮尺のある親でも車体の上向きにだけずれる()
        {
            var parent = new GameObject("Suspension");
            parent.transform.SetParent(_root.transform, false);
            parent.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            parent.transform.localScale = new Vector3(2f, 2f, 2f);
            var wheel = new GameObject("Wheel");
            wheel.transform.SetParent(parent.transform, false);
            wheel.transform.localPosition = new Vector3(0.1f, 0.2f, 0.3f);
            Vector3 before = wheel.transform.position;

            Effects.ApplyRoadWheelOffsets(_root.transform, new[] { wheel.transform },
                new[] { wheel.transform.localPosition }, new[] { 0.15f });
            Assert.That(Vector3.Distance(wheel.transform.position - before, new Vector3(0f, 0.15f, 0f)),
                Is.LessThan(Tolerance), "ワールドでは車体の上へ 0.15m だけ");

            // 同じ差をもう一度入れても積まない。
            Effects.ApplyRoadWheelOffsets(_root.transform, new[] { wheel.transform },
                new[] { new Vector3(0.1f, 0.2f, 0.3f) }, new[] { 0.15f });
            Assert.That(Vector3.Distance(wheel.transform.position - before, new Vector3(0f, 0.15f, 0f)),
                Is.LessThan(Tolerance), "累積しない");
        }

        [Test]
        public void 観戦側は静的地形への照会で表示輪を足元の高さに合わせ空振りでは全伸びにする()
        {
            var ground = new GameObject("Ground");
            ground.transform.position = new Vector3(0f, -0.3f, 0f);
            ground.AddComponent<BoxCollider>().size = new Vector3(10f, 0.1f, 10f);
            try
            {
                Transform wheel = Wheel(Quaternion.identity);
                wheel.localPosition = new Vector3(-0.5f, 0f, 0f);
                _effects.leftRoadWheels = new[] { wheel };
                _effects.leftRoadWheelRadii = new[] { 0.3f };
                _effects.leftRoadWheelCenters = new[] { new Vector3(-0.5f, 0f, 0f) };
                _effects.suspensionDistance = 0.4f;
                _effects.suspensionTargetPosition = 0.5f;
                _effects.groundMask = Physics.DefaultRaycastLayers;
                _effects.presentationOwnerMode = false;
                Physics.SyncTransforms();

                // 基準中心の高さ 0、地面の上面 -0.25。アンカー（中心+0.2）からの距離は 0.45、伸び 0.15、差は +0.05。
                _effects._UpdateRoadWheelPositions(10f, 0f);
                Assert.That(_effects.leftRoadWheelOffsets[0], Is.EqualTo(0.05f).Within(0.01f));
                Assert.That(_effects.groundQueries, Is.EqualTo(1));

                // 周期内は照会し直さない（20 Hz）。
                _effects._UpdateRoadWheelPositions(0.01f, 0.01f);
                Assert.That(_effects.groundQueries, Is.EqualTo(1), "20 Hz より速く照会しない");

                // 地面を消すと空振りで全伸び（差は x0-L = -0.2）。
                Object.DestroyImmediate(ground);
                ground = null;
                Physics.SyncTransforms();
                _effects._UpdateRoadWheelPositions(10f, 1f);
                Assert.That(_effects.leftRoadWheelOffsets[0], Is.EqualTo(-0.2f).Within(0.01f));
            }
            finally
            {
                if (ground != null)
                {
                    Object.DestroyImmediate(ground);
                }
            }
        }

        [Test]
        public void 所有側は物理輪の中心を読んで差をストローク内に収め無効な輪は基準へ戻す()
        {
            Transform wheel = Wheel(Quaternion.identity);
            wheel.localPosition = new Vector3(-0.5f, 0f, 0f);
            var physicsHolder = new GameObject("PhysicsWheel");
            physicsHolder.transform.SetParent(_root.transform, false);
            physicsHolder.transform.localPosition = new Vector3(-0.5f, 0.2f, 0f);
            WheelCollider physics = physicsHolder.AddComponent<WheelCollider>();
            physics.radius = 0.3f;
            physics.suspensionDistance = 0.4f;
            _effects.leftRoadWheels = new[] { wheel };
            _effects.leftRoadWheelRadii = new[] { 0.3f };
            _effects.leftRoadWheelCenters = new[] { new Vector3(-0.5f, 0f, 0f) };
            _effects.leftPhysicsWheels = new[] { physics };
            _effects.suspensionDistance = 0.4f;
            _effects.suspensionTargetPosition = 0.5f;
            _effects.presentationOwnerMode = true;
            Physics.SyncTransforms();

            _effects._UpdateRoadWheelPositions(10f, 0f);
            Assert.That(_effects.roadWheelReads, Is.EqualTo(1));
            Assert.That(_effects.leftRoadWheelOffsets[0], Is.InRange(-0.2f - Tolerance, 0.2f + Tolerance),
                "返る位置から求めた差がストローク内");
            Assert.That(float.IsNaN(_effects.leftRoadWheelOffsets[0]), Is.False);

            physics.enabled = false;
            _effects._UpdateRoadWheelPositions(10f, 1f);
            Assert.That(_effects.leftRoadWheelOffsets[0], Is.EqualTo(0f).Within(Tolerance), "無効な輪は基準へ戻す");
            Assert.That(wheel.localPosition.y, Is.EqualTo(0f).Within(Tolerance), "初期位置へ戻る");
        }

        [Test]
        public void 所有者交代と走行表示の初期化で古い上下の差を捨てる()
        {
            Transform wheel = Wheel(Quaternion.identity);
            wheel.localPosition = new Vector3(-0.5f, 0f, 0f);
            _effects.leftRoadWheels = new[] { wheel };
            _effects.leftRoadWheelRadii = new[] { 0.3f };
            _effects.leftRoadWheelCenters = new[] { new Vector3(-0.5f, 0f, 0f) };
            _effects.suspensionDistance = 0.4f;
            _effects.groundMask = Physics.DefaultRaycastLayers;
            _effects.presentationOwnerMode = false;
            Physics.SyncTransforms();

            // 地面なしの空振りで全伸びまで進める。
            _effects._UpdateRoadWheelPositions(10f, 0f);
            Assert.That(_effects.leftRoadWheelOffsets[0], Is.EqualTo(-0.2f).Within(0.01f));

            _effects._ResetDriveDisplay();
            Assert.That(_effects.leftRoadWheelOffsets[0], Is.EqualTo(0f).Within(Tolerance));
            Assert.That(wheel.localPosition.y, Is.EqualTo(0f).Within(Tolerance));
        }

        private void Begin()
        {
            _effects._ApplyLife();
            _effects._Advance(Vector3.zero, Vector3.zero, 1f);
        }

        /// <summary>Update と同じ入口（生存の状態・輪と履帯・エンジン音）で、車両のルートから見た前進の速さ（m/s）の 1 秒のフレームを 1 つ進める。</summary>
        private void Step(float forward, bool driven)
        {
            _effects._Step(_root.transform.rotation * new Vector3(0f, 0f, forward), Vector3.zero, driven, 1f);
        }

        /// <summary>左右の履帯の速さ（m/s）を入れて、エンジン音だけを 1 フレーム進める。</summary>
        private void RunEngine(float left, float right, bool driven, float deltaTime)
        {
            _effects.leftSpeed = left;
            _effects.rightSpeed = right;
            _effects._UpdateEngine(driven, deltaTime);
        }

        /// <summary>無音のクリップを持つ音源を置き、演出の Udon に渡す。数値は設定の既定値（アイドル 0.8・0.2、最大 1.4・0.8、基準 4 m/s、τ 0.15 秒）。</summary>
        private void AttachEngine()
        {
            var holder = new GameObject("EngineSound");
            holder.transform.SetParent(_root.transform, false);
            _source = holder.AddComponent<AudioSource>();
            if (_clip == null)
            {
                _clip = AudioClip.Create("Engine", 800, 1, 8000, false);
            }

            _source.clip = _clip;
            _source.loop = true;
            _source.playOnAwake = false;
            _effects.engineSource = _source;
        }

        /// <summary>演出の Udon の下に、生成した複製と同じく初期は無効の子を置く（破壊の表示の素材の代わり）。</summary>
        private GameObject EffectChild(string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(_effects.transform, false);
            child.SetActive(false);
            return child;
        }

        /// <summary>
        /// 健在（HP 100・世代 0）の生存の状態を置き、演出の Udon に渡す。based なら、有効な基準を持った後（オーナーの Start の後）と同じく、表示の初期化を 1 件求めた状態にする。
        /// EditMode では Life の Start が走らないので、求めた数だけを入れる。
        /// </summary>
        private YakimaTankLife AttachLife(bool based = true)
        {
            var holder = new GameObject("Life");
            holder.transform.SetParent(_root.transform, false);
            YakimaTankLife life = holder.AddComponent<YakimaTankLife>();
            life.health = 100;
            life.presentationRequests = based ? 1 : 0;
            _effects.life = life;
            return life;
        }

        /// <summary>車両のルートから見た前進の速さ（m/s）と旋回の速さ（rad/s）で、1 秒のフレームを 1 つ進める。</summary>
        private void Drive(float forward, float yaw)
        {
            Quaternion rotation = _root.transform.rotation;
            _effects._Advance(rotation * new Vector3(0f, 0f, forward), rotation * new Vector3(0f, yaw, 0f), 1f);
        }

        /// <summary>
        /// Update と同じく、フレームの秒数を <see cref="Effects.FrameSeconds"/> に通して 1 フレーム進める。
        /// Update そのものは呼ばない。EditMode では Time.deltaTime を決められないため。
        /// </summary>
        private void DriveFrame(float forward, float frameSeconds)
        {
            Quaternion rotation = _root.transform.rotation;
            _effects._Advance(rotation * new Vector3(0f, 0f, forward), Vector3.zero, Effects.FrameSeconds(frameSeconds));
        }

        private Transform Wheel(Quaternion rotation)
        {
            var wheel = new GameObject("Wheel");
            wheel.transform.SetParent(_root.transform, false);
            wheel.transform.localRotation = rotation;
            return wheel.transform;
        }

        private void SetRoadWheels(Transform left, float leftRadius, Transform right, float rightRadius)
        {
            _effects.leftRoadWheels = new[] { left };
            _effects.leftRoadWheelRadii = new[] { leftRadius };
            _effects.rightRoadWheels = new[] { right };
            _effects.rightRoadWheelRadii = new[] { rightRadius };
        }

        private static void AssertRotation(Transform wheel, Quaternion expected, string message)
        {
            Assert.That(Quaternion.Angle(wheel.localRotation, expected), Is.LessThan(AngleTolerance), message);
        }
    }
}
