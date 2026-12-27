using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Tsvrc.UdonTestKit;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 生成した車両を ClientSim の中で Udon VM として動かし、走行の判定（仕様書 3 節の表）を確かめる。
    /// どの生成物で確かめるかは派生のクラスが決める（製品のテストは立方体のモデル、開発環境は実際のモデル）。
    /// 生成は Play に入る前に済ませておく。Play 中に U# の Prefab を作ると Udon に値が入らないため。
    /// 同期のテスト（0.3.0）は同じクラスの別のファイルにある。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase : ClientSimTestBase, IPrebuildSetup, IPostBuildCleanup
    {
        private GameObject _prefab;
        private YakimaTankSetupSettingsV0_8 _settings;
        private GameObject _vehicleRoot;
        private UdonBehaviour _vehicle;

        protected YakimaTankDriveTestBase(string sceneName) : base(TestScene.Empty(sceneName))
        {
        }

        /// <summary>生成に使った設定。出力先の Prefab が生成済みであること。</summary>
        protected abstract YakimaTankSetupSettingsV0_8 LoadSettings();

        /// <summary>車両を置く高さ（床の上面は 0）。転輪が床にめり込まず、落ちる距離が短い高さ。</summary>
        protected virtual float SpawnHeight => 0.1f;

        /// <summary>
        /// 床と車両を置く。withPlayer なら先に ClientSim を始め、ローカルのプレイヤーと座席（VRCStation）の処理を使えるようにする。
        /// 走行だけのテストでは始めない（Udon VM だけで足りる）。settings を渡せば、その設定で生成した車両を置く（既定は <see cref="LoadSettings"/>）。
        /// </summary>
        private IEnumerator Place(bool withPlayer = false, YakimaTankSetupSettingsV0_8 settings = null)
        {
            if (withPlayer)
            {
                yield return Session.Start();
            }

            _settings = settings != null ? settings : LoadSettings();
            Assert.That(_settings, Is.Not.Null, "設定が読めない");
            _prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(_prefab, Is.Not.Null, "生成した車両がない: " + _settings.outputPrefabPath);

            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Floor";
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(400f, 1f, 400f);

            _vehicleRoot = YakimaTankPlayTuning.Spawn(_prefab, new Vector3(0f, SpawnHeight, 0f), Quaternion.identity);
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            UdonBehaviour[] vehicles = Vehicles();
            Assert.That(vehicles, Has.Length.EqualTo(1), "車両が 1 台ではない（判定にならない）: " +
                string.Join(", ", vehicles.Select(v => $"{v.gameObject.scene.name}:{v.transform.root.name}:{v.SyncMethod}")));
            yield return WaitReady(_vehicle);
            yield return PhysicsSeconds(1f);
        }

        private static UdonBehaviour[] Vehicles()
        {
            return Object.FindObjectsOfType<UdonBehaviour>()
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicle))
                .ToArray();
        }

        private static IEnumerator WaitReady(UdonBehaviour vehicle)
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!(vehicle.GetProgramVariable(nameof(YakimaTankVehicle.isReady)) is bool ready && ready) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(vehicle.GetProgramVariable(nameof(YakimaTankVehicle.isReady)), Is.True, "車両が動き出せる状態にならない");
        }

        /// <summary>
        /// 経過した物理の時間で待つ。物理の回数では数えない。ClientSim を始めると、刻み幅が ClientSim の設定（既定で毎秒 90 回）に変わるため。
        /// </summary>
        private static IEnumerator PhysicsSeconds(float seconds)
        {
            double start = Time.fixedTimeAsDouble;
            while (!Elapsed(start, seconds))
            {
                yield return new WaitForFixedUpdate();
            }
        }

        /// <summary>刻み幅の足し算の丸めで、ちょうどの回数の後に 1 回余計に待たないよう、少しだけ手前で区切る。</summary>
        private static bool Elapsed(double start, float seconds)
        {
            return Time.fixedTimeAsDouble - start >= seconds - 1e-4;
        }

        private float _fixedDeltaTime;
        private int _targetFrameRate;

        [SetUp]
        public void RememberTiming()
        {
            _fixedDeltaTime = Time.fixedDeltaTime;
            _targetFrameRate = Application.targetFrameRate;
        }

        /// <summary>
        /// 基底の TearDown で ClientSim を終えた後に、刻み幅を戻し、シーンを閉じる前に少し待つ。
        /// ClientSim は送る要求（RequestSerialization）を、セッションをまたいで残る仕組みで 50 ミリ秒ごとにまとめて処理する。
        /// その前にシーンを閉じて車両が消えると、次のテストの間に消えた Udon に触れて例外のログを出し、そのテストが失敗する。
        /// </summary>
        [UnityTearDown]
        public IEnumerator RestoreTimingAfterSession()
        {
            RestoreTiming();
            // 止めてから待つ。動いたままだと、待っている間にも新しい要求が積まれる。
            if (_vehicleRoot != null)
            {
                _vehicleRoot.SetActive(false);
            }

            if (_other != null)
            {
                _other.SetActive(false);
            }

            _other = null;
            foreach (GameObject extra in _extraVehicles)
            {
                if (extra != null)
                {
                    extra.SetActive(false);
                }
            }

            _extraVehicles.Clear();
            if (_reset != null)
            {
                _reset.gameObject.SetActive(false);
            }

            _reset = null;
            if (_bot != null)
            {
                _bot.gameObject.SetActive(false);
            }

            _bot = null;
            if (_botPanel != null)
            {
                _botPanel.SetActive(false);
            }

            _botPanel = null;

            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 0.2f)
            {
                yield return null;
            }
        }

        /// <summary>ClientSim は始めるときに刻み幅と目標のフレームレートを変え、終えても戻さない。後のテストの刻み幅が変わらないように戻す。</summary>
        private void RestoreTiming()
        {
            Time.fixedDeltaTime = _fixedDeltaTime;
            Application.targetFrameRate = _targetFrameRate;
        }

        /// <summary>直接の走行の要求を入れる。採用は次の物理の更新。</summary>
        private void SetInput(float throttle, float steer, float brake)
        {
            SetInputOn(_vehicle, throttle, steer, brake);
        }

        private static void SetInputOn(UdonBehaviour vehicle, float throttle, float steer, float brake)
        {
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.directThrottle), throttle);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.directSteer), steer);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.directBrake), brake);
        }

        private Rigidbody Body => _vehicleRoot.GetComponent<Rigidbody>();

        private float ForwardSpeed => Vector3.Dot(Body.velocity, _vehicleRoot.transform.forward);

        private YakimaTankSetupSettingsV0_8 Working(System.Action<YakimaTankSetupSettingsV0_8> change)
        {
            YakimaTankSetupSettingsV0_8 working = Object.Instantiate(_settings);
            change(working);
            return working;
        }

        private UdonBehaviour Part(System.Type type)
        {
            UdonBehaviour part = YakimaTankRuntimeValues.FindBehaviour(_vehicleRoot, type);
            Assert.That(part, Is.Not.Null, type.Name + " がない");
            return part;
        }

        private static bool Flag(UdonBehaviour behaviour, string name)
        {
            return behaviour.GetProgramVariable(name) is bool value && value;
        }

        private Collider BoardingArea => Part(typeof(YakimaTankBoarding)).GetComponent<Collider>();

        /// <summary>乗車の判定を Interact して、自分が座るのを待つ。</summary>
        private IEnumerator Board()
        {
            Part(typeof(YakimaTankBoarding)).SendCustomEvent("_interact");
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!Flag(seat, nameof(YakimaTankSeat.localSeated)) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.True, "座れない");
        }

        /// <summary>
        /// 座ったまま ClientSim を終えると、ClientSim の後片付けが消えたプレイヤーの移動を戻そうとして例外を出す。
        /// ClientSim を終える（基底の TearDown）前に降りておく。2 台目の車両（<see cref="_other"/>）に乗るテストもある。
        /// </summary>
        [TearDown]
        public void LeaveSeat()
        {
            foreach (GameObject root in new[] { _vehicleRoot, _other })
            {
                UdonBehaviour seat = root == null ? null : YakimaTankRuntimeValues.FindBehaviour(root, typeof(YakimaTankSeat));
                if (seat != null && Flag(seat, nameof(YakimaTankSeat.localSeated)))
                {
                    seat.GetComponent<VRC.SDK3.Components.VRCStation>().ExitStation(VRC.SDKBase.Networking.LocalPlayer);
                }
            }
        }

        /// <summary>VRCStation の標準の降り方（Space・ジャンプ）と同じ口で降りる。</summary>
        private IEnumerator Exit()
        {
            var station = Part(typeof(YakimaTankSeat)).GetComponent<VRC.SDK3.Components.VRCStation>();
            station.ExitStation(VRC.SDKBase.Networking.LocalPlayer);
            yield return null;
        }

        /// <summary>入力アダプターを止めて、キーや手の入力が操作値を上書きしないようにする。</summary>
        private void StopAdapters()
        {
            Part(typeof(YakimaTankDesktopInput)).SetProgramVariable(nameof(YakimaTankDesktopInput.isActive), false);
            Part(typeof(YakimaTankVRInput)).SetProgramVariable(nameof(YakimaTankVRInput.isActive), false);
        }

        private void SetControl(float throttle, int gear, float steering, float brake)
        {
            UdonBehaviour control = Part(typeof(YakimaTankControlState));
            control.SetProgramVariable(nameof(YakimaTankControlState.throttle), throttle);
            control.SetProgramVariable(nameof(YakimaTankControlState.gear), gear);
            control.SetProgramVariable(nameof(YakimaTankControlState.steering), steering);
            control.SetProgramVariable(nameof(YakimaTankControlState.brake), brake);
        }

        [UnityTest]
        public IEnumerator 乗ると自分の入力が有効になり乗車の判定が無効になる()
        {
            yield return Place(withPlayer: true);
            Assert.That(BoardingArea.enabled, Is.True, "乗る前から判定が無効（判定にならない）");

            yield return Board();

            Assert.That(Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), Is.True, "Desktop の入力（ClientSim は Desktop）");
            Assert.That(Flag(Part(typeof(YakimaTankVRInput)), nameof(YakimaTankVRInput.isActive)), Is.False);
            Assert.That(Flag(_vehicle, nameof(YakimaTankVehicle.localDriverSeated)), Is.True);
            Assert.That(BoardingArea.enabled, Is.False);
        }

        [UnityTest]
        public IEnumerator 座って操作値でアクセルを踏むと2秒に0点5メートル以上まっすぐ進む()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            StopAdapters();
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(2f);

            Vector3 moved = _vehicleRoot.transform.position - start;
            float along = Vector3.Dot(moved, forward);
            float side = Vector3.ProjectOnPlane(Vector3.ProjectOnPlane(moved, forward), Vector3.up).magnitude;
            Assert.That(along, Is.GreaterThanOrEqualTo(0.5f));
            Assert.That(side, Is.LessThan(along * 0.2f));
        }

        [UnityTest]
        public IEnumerator 座って後退のギアでアクセルを踏むと2秒に0点5メートル以上後ろへ進む()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            StopAdapters();
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetControl(1f, YakimaTankControlState.GearReverse, 0f, 0f);
            yield return PhysicsSeconds(2f);

            Assert.That(Vector3.Dot(_vehicleRoot.transform.position - start, forward), Is.LessThanOrEqualTo(-0.5f));
        }

        [UnityTest]
        public IEnumerator 座ってハンドルだけで2秒に右へ20度以上回りその場から1メートル以上動かない()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            StopAdapters();
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetControl(0f, YakimaTankControlState.GearForward, 1f, 0f);
            yield return PhysicsSeconds(2f);

            Assert.That(Vector3.SignedAngle(forward, _vehicleRoot.transform.forward, Vector3.up), Is.GreaterThanOrEqualTo(20f), "右へ回った角度");
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, start), Is.LessThan(1f));
        }

        [UnityTest]
        public IEnumerator 座ってブレーキの操作値で2秒以内に秒速0点2メートル未満まで止まる()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            StopAdapters();
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(ForwardSpeed, Is.GreaterThan(1f), "止める前に速度が出ていない（判定にならない）");

            SetControl(0f, YakimaTankControlState.GearForward, 0f, 1f);
            double start = Time.fixedTimeAsDouble;
            while (Body.velocity.magnitude >= 0.2f && !Elapsed(start, 2f))
            {
                yield return new WaitForFixedUpdate();
            }

            Assert.That(Body.velocity.magnitude, Is.LessThan(0.2f));
        }

        /// <summary>ジャンプの入力を座席の Udon に送る（押す・離す）。</summary>
        private void Jump(bool pressed)
        {
            Part(typeof(YakimaTankSeat)).RunInputEvent(UdonManager.UDON_INPUT_JUMP,
                new VRC.Udon.Common.UdonInputEventArgs(pressed, VRC.Udon.Common.HandType.RIGHT));
        }

        [UnityTest]
        public IEnumerator 座ってジャンプの入力を押すと降りる()
        {
            yield return Place(withPlayer: true);
            yield return Board();

            Jump(true);
            yield return null;

            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False);
            Assert.That(BoardingArea.enabled, Is.True, "降りたのに乗車の判定が戻らない");
        }

        [UnityTest]
        public IEnumerator 座ってジャンプの入力を離しただけでは降りない()
        {
            yield return Place(withPlayer: true);
            yield return Board();

            Jump(false);
            yield return null;

            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.True);
        }

        [UnityTest]
        public IEnumerator 座っていないときにジャンプの入力を押しても座席と乗車の判定は変わらない()
        {
            yield return Place(withPlayer: true);

            Jump(true);
            yield return null;

            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False);
            Assert.That(BoardingArea.enabled, Is.True);
        }

        [UnityTest]
        public IEnumerator 秒速3メートル以上で前進してから降りると入力が止まり操作値が初期値に戻り5秒以内に止まり乗車の判定が戻る()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            StopAdapters();
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            double start = Time.fixedTimeAsDouble;
            while (ForwardSpeed < 3f && !Elapsed(start, 10f))
            {
                yield return new WaitForFixedUpdate();
            }

            Assert.That(ForwardSpeed, Is.GreaterThanOrEqualTo(3f), "降りる前に秒速 3 メートルに届かない（判定にならない）");

            yield return Exit();

            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False, "降りていない");
            Assert.That(Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), Is.False);
            Assert.That(Flag(Part(typeof(YakimaTankVRInput)), nameof(YakimaTankVRInput.isActive)), Is.False);
            Assert.That(Flag(_vehicle, nameof(YakimaTankVehicle.localDriverSeated)), Is.False);
            UdonBehaviour control = Part(typeof(YakimaTankControlState));
            Assert.That(control.GetProgramVariable(nameof(YakimaTankControlState.throttle)), Is.EqualTo(0f));
            Assert.That(control.GetProgramVariable(nameof(YakimaTankControlState.steering)), Is.EqualTo(0f));
            Assert.That(control.GetProgramVariable(nameof(YakimaTankControlState.gear)), Is.EqualTo(YakimaTankControlState.GearForward));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.throttleInput)), Is.EqualTo(0f));
            Assert.That(BoardingArea.enabled, Is.True, "乗車の判定が戻らない");

            double stopStart = Time.fixedTimeAsDouble;
            while (Body.velocity.magnitude >= 0.2f && !Elapsed(stopStart, 5f))
            {
                yield return new WaitForFixedUpdate();
            }

            Assert.That(Body.velocity.magnitude, Is.LessThan(0.2f), "5 秒以内に止まらない");
        }

        [UnityTest]
        public IEnumerator 再適用で座席のずらしとVRの調整値が座席と入力のUdonに入る()
        {
            yield return Place();
            var offset = new Vector3(0.1f, 0.3f, -0.2f);

            YakimaTankPlayTuning.Reapply(_vehicle, Working(w =>
            {
                w.seatOffset = offset;
                w.maxTwistAngle = 30f;
                w.deadzone = 0.2f;
            }));

            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            UdonBehaviour vr = Part(typeof(YakimaTankVRInput));
            Assert.That(seat.GetProgramVariable(nameof(YakimaTankSeat.seatOffset)), Is.EqualTo(offset));
            Assert.That(vr.GetProgramVariable(nameof(YakimaTankVRInput.maxTwistAngle)), Is.EqualTo(30f));
            Assert.That(vr.GetProgramVariable(nameof(YakimaTankVRInput.deadzone)), Is.EqualTo(0.2f));
            Transform seatTransform = seat.transform;
            var anchor = (Transform)seat.GetProgramVariable(nameof(YakimaTankSeat.seatAnchor));
            Vector3 expected = anchor.position + anchor.rotation * offset;
            Assert.That(Vector3.Distance(seatTransform.position, expected), Is.LessThan(1e-3f), "座席がずらした所にない");
        }

        [UnityTest]
        public IEnumerator デバッグUIは付いて行く設定なら車体から見た位置を保ち留まる設定なら動かない()
        {
            yield return Place();
            GameObject prefab = YakimaTankDebugPanelPlacement.LoadPrefab();
            Assert.That(prefab, Is.Not.Null, "デバッグ UI の Prefab がない");
            GameObject follower = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity);
            UdonBehaviour followerUdon = YakimaTankRuntimeValues.FindBehaviour(follower, typeof(YakimaTankDebugPanel));
            followerUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.vehicle), _vehicle);
            var fixedPosition = new Vector3(5f, 1f, 5f);
            GameObject stayer = YakimaTankPlayTuning.Spawn(prefab, fixedPosition, Quaternion.identity);
            UdonBehaviour stayerUdon = YakimaTankRuntimeValues.FindBehaviour(stayer, typeof(YakimaTankDebugPanel));
            stayerUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.vehicle), _vehicle);
            stayerUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.followVehicle), false);

            Vector3 start = _vehicleRoot.transform.position;
            SetInput(1f, 0.3f, 0f);
            yield return PhysicsSeconds(2f);

            // パネルはそのフレームの LateUpdate で車体に付いて行く。yield return null の後は次のフレームの Update の後で、
            // 車体だけが先に動いている（重いモデルほど 1 フレームのずれが大きい）。LateUpdate が済んだフレームの終わりで比べる。
            yield return new WaitForEndOfFrame();
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, start), Is.GreaterThan(0.5f), "車両が動いていない（判定にならない）");

            var followPosition = (Vector3)followerUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.followPosition));
            var followRotation = (Vector3)followerUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.followRotation));
            Transform body = _vehicleRoot.transform;
            Assert.That(Vector3.Distance(follower.transform.position, body.TransformPoint(followPosition)), Is.LessThan(0.01f));
            Assert.That(Quaternion.Angle(follower.transform.rotation, body.rotation * Quaternion.Euler(followRotation)), Is.LessThan(0.1f));
            Assert.That(stayer.transform.position, Is.EqualTo(fixedPosition));
        }

        [UnityTest]
        public IEnumerator 置いて1秒で全部の転輪が接地し車体は傾かない()
        {
            yield return Place();
            WheelCollider[] wheels = _vehicleRoot.GetComponentsInChildren<WheelCollider>();
            Assert.That(wheels.All(w => w.isGrounded), Is.True, "接地していない転輪がある");
            Assert.That(Vector3.Angle(_vehicleRoot.transform.up, Vector3.up), Is.LessThan(5f));
        }

        [UnityTest]
        public IEnumerator 前進の入力で2秒に0点5メートル以上まっすぐ進む()
        {
            yield return Place();
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(2f);

            Vector3 moved = _vehicleRoot.transform.position - start;
            float along = Vector3.Dot(moved, forward);
            float side = Vector3.ProjectOnPlane(Vector3.ProjectOnPlane(moved, forward), Vector3.up).magnitude;
            Assert.That(along, Is.GreaterThanOrEqualTo(0.5f));
            Assert.That(side, Is.LessThan(along * 0.2f));
        }

        [UnityTest]
        public IEnumerator 後退の入力で2秒に0点5メートル以上後ろへ進む()
        {
            yield return Place();
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetInput(-1f, 0f, 0f);
            yield return PhysicsSeconds(2f);

            Assert.That(Vector3.Dot(_vehicleRoot.transform.position - start, forward), Is.LessThanOrEqualTo(-0.5f));
        }

        [UnityTest]
        public IEnumerator 前進の速度は最高速度の110パーセントを越えない()
        {
            yield return Place();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.maxForwardSpeed = 3f));
            yield return PhysicsSeconds(0.5f);
            SetInput(1f, 0f, 0f);
            float fastest = 0f;
            double start = Time.fixedTimeAsDouble;
            while (!Elapsed(start, 6f))
            {
                yield return new WaitForFixedUpdate();
                fastest = Mathf.Max(fastest, ForwardSpeed);
            }

            Assert.That(fastest, Is.GreaterThan(2f), "最高速度の近くまで加速していない（判定にならない）");
            Assert.That(fastest, Is.LessThanOrEqualTo(3f * 1.1f));
        }

        [UnityTest]
        public IEnumerator 旋回の入力だけで2秒に右へ20度以上回りその場から1メートル以上動かない()
        {
            yield return Place();
            Vector3 start = _vehicleRoot.transform.position;
            Vector3 forward = _vehicleRoot.transform.forward;
            SetInput(0f, 1f, 0f);
            yield return PhysicsSeconds(2f);

            float turned = Vector3.SignedAngle(forward, _vehicleRoot.transform.forward, Vector3.up);
            Assert.That(turned, Is.GreaterThanOrEqualTo(20f), "右へ回った角度");
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, start), Is.LessThan(1f));
        }

        [UnityTest]
        public IEnumerator ブレーキで2秒以内に秒速0点2メートル未満まで止まる()
        {
            yield return Place();
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(ForwardSpeed, Is.GreaterThan(1f), "止める前に速度が出ていない（判定にならない）");

            SetInput(0f, 0f, 1f);
            double start = Time.fixedTimeAsDouble;
            while (Body.velocity.magnitude >= 0.2f && !Elapsed(start, 2f))
            {
                yield return new WaitForFixedUpdate();
            }

            Assert.That(Body.velocity.magnitude, Is.LessThan(0.2f));
        }

        [UnityTest]
        public IEnumerator 再適用すると最初の位置に戻り入力が0になり新しい質量になる()
        {
            yield return Place();
            Vector3 spawn = (Vector3)_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.spawnPosition));
            int generation = (int)_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.generation));
            SetInput(1f, 0.5f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, spawn), Is.GreaterThan(0.3f), "走っていない（判定にならない）");

            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.mass = 15000f));

            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, spawn), Is.LessThan(0.01f));
            Assert.That(Body.velocity.magnitude, Is.LessThan(0.01f));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.throttleInput)), Is.EqualTo(0f));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.steerInput)), Is.EqualTo(0f));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.brakeInput)), Is.EqualTo(0f));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.turnRate)), Is.EqualTo(0f), "旋回の速さが前の走行から残っている");
            // 1e-3 は相対の許容差（float の質量の丸めを見込む）。
            Assert.That(Body.mass, Is.EqualTo(15000f).Within(15000f * 1e-3f));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.generation)), Is.EqualTo(generation + 1));
        }

        [UnityTest]
        public IEnumerator 再適用の値が不正なら転輪の駆動を外して止まったままにする()
        {
            yield return Place();
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(ForwardSpeed, Is.GreaterThan(1f), "止める前に速度が出ていない（判定にならない）");

            LogAssert.Expect(LogType.Error, new Regex(@"\[YakimaTank\].*mass"));
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.mass = 0f));
            yield return PhysicsSeconds(1f);

            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.isReady)), Is.False);
            Assert.That(_vehicleRoot.GetComponentsInChildren<WheelCollider>().Select(w => w.motorTorque), Is.All.EqualTo(0f), "駆動のトルクが残っている");
            Assert.That(Body.velocity.magnitude, Is.LessThan(0.2f));
        }

        [UnityTest]
        public IEnumerator 出し直すと車両は1台のまま新しい値で動き部品の参照は新しい車両の中で閉じる()
        {
            yield return Place();
            GameObject old = _vehicleRoot;
            _vehicleRoot = YakimaTankPlayTuning.Respawn(old, _prefab, Working(w => w.mass = 15000f));
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return null;

            Assert.That(old == null, Is.True, "前の車両が残っている");
            Assert.That(Vehicles(), Has.Length.EqualTo(1));
            Assert.That(Body.mass, Is.EqualTo(15000f).Within(15000f * 1e-3f));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.body)), Is.SameAs(Body));
            foreach (string field in new[] { nameof(YakimaTankVehicle.leftWheels), nameof(YakimaTankVehicle.rightWheels) })
            {
                var wheels = (System.Array)_vehicle.GetProgramVariable(field);
                Assert.That(wheels.Cast<Component>().All(w => w != null && w.transform.IsChildOf(_vehicleRoot.transform)), Is.True, field);
            }

            yield return PhysicsSeconds(1f);
            Vector3 start = _vehicleRoot.transform.position;
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(Vector3.Dot(_vehicleRoot.transform.position - start, _vehicleRoot.transform.forward), Is.GreaterThan(0.5f), "出し直した車両が進まない");
        }

        [UnityTest]
        public IEnumerator 出し直すと前の車両を表示していたデバッグUIが新しい車両に付いて行きその操作値を表示する()
        {
            yield return Place();
            GameObject panel = YakimaTankPlayTuning.Spawn(YakimaTankDebugPanelPlacement.LoadPrefab(), Vector3.zero, Quaternion.identity);
            UdonBehaviour panelUdon = YakimaTankRuntimeValues.FindBehaviour(panel, typeof(YakimaTankDebugPanel));
            panelUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.vehicle), _vehicle);
            var followPosition = new Vector3(1f, 3f, -2f);
            var followRotation = new Vector3(0f, 20f, 0f);
            panelUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.followPosition), followPosition);
            panelUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.followRotation), followRotation);

            _vehicleRoot = YakimaTankPlayTuning.Respawn(_vehicleRoot, _prefab, Working(_ => { }));
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return PhysicsSeconds(1f);

            Assert.That(panelUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.vehicle)), Is.SameAs(_vehicle), "パネルが新しい車両を表示していない");
            Assert.That(panelUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.followVehicle)), Is.True);
            Assert.That(panelUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.followPosition)), Is.EqualTo(followPosition));
            Assert.That(panelUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.followRotation)), Is.EqualTo(followRotation));

            Vector3 start = _vehicleRoot.transform.position;
            const float steering = 0.5f;
            Part(typeof(YakimaTankControlState)).SetProgramVariable(nameof(YakimaTankControlState.steering), steering);
            SetInput(1f, 0.3f, 0f);
            yield return PhysicsSeconds(2f);
            yield return new WaitForEndOfFrame();
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, start), Is.GreaterThan(0.5f), "出し直した車両が動いていない（判定にならない）");

            Transform body = _vehicleRoot.transform;
            Assert.That(Vector3.Distance(panel.transform.position, body.TransformPoint(followPosition)), Is.LessThan(0.01f), "新しい車両に付いて行かない");
            Assert.That(Quaternion.Angle(panel.transform.rotation, body.rotation * Quaternion.Euler(followRotation)), Is.LessThan(0.1f));
            var bar = (Transform)panelUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.steeringBar));
            Assert.That(bar.localScale.x, Is.EqualTo(YakimaTankDebugPanel.GaugeWidth(steering, YakimaTankDebugPanel.GaugeHalfWidth)).Within(1e-5f), "新しい車両の操作値がゲージに出ない");
            Assert.That(bar.localPosition.x, Is.EqualTo(YakimaTankDebugPanel.GaugeCenter(steering, YakimaTankDebugPanel.GaugeHalfWidth)).Within(1e-5f));
        }

        [UnityTest]
        public IEnumerator 出し直しても別の車両を表示しているデバッグUIは変えない()
        {
            yield return Place();
            GameObject other = YakimaTankPlayTuning.Spawn(_prefab, new Vector3(10f, SpawnHeight, 0f), Quaternion.identity);
            UdonBehaviour otherVehicle = YakimaTankRuntimeValues.FindVehicle(other);
            GameObject panel = YakimaTankPlayTuning.Spawn(YakimaTankDebugPanelPlacement.LoadPrefab(), Vector3.zero, Quaternion.identity);
            UdonBehaviour panelUdon = YakimaTankRuntimeValues.FindBehaviour(panel, typeof(YakimaTankDebugPanel));
            panelUdon.SetProgramVariable(nameof(YakimaTankDebugPanel.vehicle), otherVehicle);

            _vehicleRoot = YakimaTankPlayTuning.Respawn(_vehicleRoot, _prefab, Working(_ => { }));
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return null;

            Assert.That(panelUdon.GetProgramVariable(nameof(YakimaTankDebugPanel.vehicle)), Is.SameAs(otherVehicle));
        }

        [UnityTest]
        public IEnumerator 物理の秒で待つと刻み幅が毎秒50回でも90回でも指定の秒数だけ物理が進む()
        {
            foreach (int rate in new[] { 50, 90 })
            {
                Time.fixedDeltaTime = 1f / rate;
                yield return new WaitForFixedUpdate();
                double start = Time.fixedTimeAsDouble;
                yield return PhysicsSeconds(2f);

                Assert.That(Time.fixedTimeAsDouble - start, Is.EqualTo(2.0).Within(0.5 / rate), $"毎秒 {rate} 回");
            }
        }

        [UnityTest]
        public IEnumerator ClientSimで変わった刻み幅と目標のフレームレートを後処理で元に戻す()
        {
            // 前に流れたほかのテストが ClientSim の刻み幅を残していても判定になるよう、Unity の既定の値から始める。
            const float before = 0.02f;
            Time.fixedDeltaTime = before;
            Application.targetFrameRate = -1;
            RememberTiming();
            yield return Place(withPlayer: true);
            Assert.That(Time.fixedDeltaTime, Is.Not.EqualTo(before), "ClientSim が刻み幅を変えていない（判定にならない）");

            yield return RestoreTimingAfterSession();

            Assert.That(Time.fixedDeltaTime, Is.EqualTo(before));
            Assert.That(Application.targetFrameRate, Is.EqualTo(-1));
        }
    }
}
