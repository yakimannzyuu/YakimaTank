using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using VRC.Udon.Common;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;
using Object = UnityEngine.Object;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 車体の同期と所有権（仕様書 0.3.0 の 3 節の PlayMode）。
    /// ClientSim は別のクライアントからの受信を再現できないので、受ける状態は <see cref="YakimaTankVehicleSync._AcceptState"/> に直接入れる。
    /// また、ワールドのオブジェクトの Manual の同期を送らない（OnPreSerialization・OnPostSerialization を呼ばない）ので、
    /// 送る要求が増えたら、テストが VRChat と同じ順に呼ぶ。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private const string RegistryWorkspaceName = "PlayModeRegistry";
        private const float Interval = 0.1f;

        private static string RegistryPrefabPath => new TestWorkspace(RegistryWorkspaceName).Folder + "/Registry.prefab";

        private static string ResetPrefabPath => new TestWorkspace(RegistryWorkspaceName).Folder + "/ResetController.prefab";

        private static string BotModePrefabPath => new TestWorkspace(RegistryWorkspaceName).Folder + "/BotModeSettings.prefab";

        private static string BotPanelPrefabPath => new TestWorkspace(RegistryWorkspaceName).Folder + "/BotPanel.prefab";

        /// <summary>
        /// シーンの車両の一覧・全車両リセットの受付・Bot の設定・Bot の行のパネルの Prefab を、Play に入る前に作る（Play 中に U# の部品を足すと Udon に値が入らない）。
        /// 一覧の中身は、Play 中に置いた車両で埋める。受付の一覧の参照も Play 中に入れる。
        /// </summary>
        public virtual void Setup()
        {
            new TestWorkspace(RegistryWorkspaceName);
            Scene preview = EditorSceneManager.NewPreviewScene();
            GameObject root = YakimaTankSetupService.CreateInScene(preview, "Registry");
            var registry = UdonSharpUndo.AddComponent<YakimaTankVehicleRegistry>(root);
            UdonSharpEditorUtility.CopyProxyToUdon(registry);
            UdonSharpEditorUtility.GetBackingUdonBehaviour(registry).SyncMethod = Networking.SyncType.None;
            PrefabUtility.SaveAsPrefabAsset(root, RegistryPrefabPath);

            GameObject resetRoot = YakimaTankSetupService.CreateInScene(preview, "ResetController");
            var reset = UdonSharpUndo.AddComponent<YakimaTankResetController>(resetRoot);
            UdonSharpEditorUtility.CopyProxyToUdon(reset);
            UdonSharpEditorUtility.GetBackingUdonBehaviour(reset).SyncMethod = Networking.SyncType.Manual;
            PrefabUtility.SaveAsPrefabAsset(resetRoot, ResetPrefabPath);

            GameObject botRoot = YakimaTankSetupService.CreateInScene(preview, "BotModeSettings");
            var bot = UdonSharpUndo.AddComponent<YakimaTankBotModeSettings>(botRoot);
            UdonSharpEditorUtility.CopyProxyToUdon(bot);
            UdonSharpEditorUtility.GetBackingUdonBehaviour(bot).SyncMethod = Networking.SyncType.Manual;
            PrefabUtility.SaveAsPrefabAsset(botRoot, BotModePrefabPath);

            GameObject panelRoot = YakimaTankSetupService.CreateInScene(preview, YakimaTankResetPanelPlacement.VehicleRowsName);
            Assert.That(YakimaTankResetPanelPlacement.TryLoadMaterials(new[] { "Board", "Frame", "Bar", "Fire" }, out Material[] materials, out string materialError), Is.True, materialError);
            YakimaTankBotPanelPlacement.Build(panelRoot.transform, 2, materials, null);
            PrefabUtility.SaveAsPrefabAsset(panelRoot, BotPanelPrefabPath);
            YakimaTankSetupService.DeferCleanup(() =>
            {
                Object.DestroyImmediate(panelRoot);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(resetRoot);
                Object.DestroyImmediate(botRoot);
                EditorSceneManager.ClosePreviewScene(preview);
            });

            GenerateTrackVehicles();
            GenerateFireVehicle();
        }

        public virtual void Cleanup()
        {
            new TestWorkspace(RegistryWorkspaceName).Dispose();
            DisposeTrackVehicles();
            DisposeFireVehicle();
            TestWorkspace.DeleteRootIfEmpty();
        }

        private UdonBehaviour SyncUdon => Part(typeof(Sync));

        private static T Read<T>(UdonBehaviour behaviour, string name)
        {
            return (T)behaviour.GetProgramVariable(name);
        }

        // 表示補正（#41 SPEC §1.5）の内部の変数。公開していないので名前で読む。名前を変えたらここを直す。
        private const string HasCorrectionName = "_hasCorrection";
        private const string CorrectionPositionName = "_correctionPosition";
        private const string CorrectionTimeName = "_correctionTime";

        private int _served;

        /// <summary>テストのクラスは全部のテストで 1 つなので、テストごとに数え直す。</summary>
        [SetUp]
        public void ResetServed()
        {
            _served = 0;
        }

        /// <summary>送る要求が増えていたら、VRChat と同じく OnPreSerialization・OnPostSerialization を呼ぶ。</summary>
        private void Serve()
        {
            UdonBehaviour sync = SyncUdon;
            int requested = Read<int>(sync, nameof(Sync.requestedCount));
            if (requested > _served)
            {
                _served = requested;
                sync.OnPreSerialization();
                sync.OnPostSerialization(new SerializationResult(true, 100));
            }
        }

        /// <summary>送る間隔は実時間で数えるので、実時間で待ちながら送る要求に応える。</summary>
        private IEnumerator ServeFor(float seconds)
        {
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return null;
                Serve();
            }
        }

        private void Inject(int sender, int epoch, float sendTime, Vector3 position, Quaternion rotation, Vector3 velocity, bool stopped, int driver = Sync.NoPlayer,
            Vector3 angular = default, float throttle = 0f, float steer = 0f, float brake = 0f, float? engineRpm = null)
        {
            InjectInto(SyncUdon, sender, epoch, sendTime, position, rotation, velocity, stopped, driver, angular,
                throttle: throttle, steer: steer, brake: brake, engineRpm: engineRpm);
        }

        /// <summary>
        /// 受ける車体の状態を入れる。applied は #7 の適用済みの番号（既定は初期基準の 0）、format は形式（既定は今の形式3）。
        /// 拡張値は、指定がなければ有人は中立＋アイドル、無人は4値とも0にする（形式3の決まった形）。
        /// </summary>
        private static void InjectInto(UdonBehaviour sync, int sender, int epoch, float sendTime, Vector3 position, Quaternion rotation, Vector3 velocity, bool stopped,
            int driver = Sync.NoPlayer, Vector3 angular = default, int applied = 0, byte format = Sync.SyncFormat,
            float throttle = 0f, float steer = 0f, float brake = 0f, float? engineRpm = null)
        {
            sync.SetProgramVariable(nameof(Sync.syncFormat), format);
            sync.SetProgramVariable(nameof(Sync.syncResetApplied), applied);
            sync.SetProgramVariable(nameof(Sync.syncEpoch), epoch);
            sync.SetProgramVariable(nameof(Sync.syncPosition), position);
            sync.SetProgramVariable(nameof(Sync.syncRotation), rotation);
            sync.SetProgramVariable(nameof(Sync.syncVelocity), velocity);
            sync.SetProgramVariable(nameof(Sync.syncAngularVelocity), angular);
            sync.SetProgramVariable(nameof(Sync.syncStopped), stopped);
            sync.SetProgramVariable(nameof(Sync.syncDriver), driver);
            sync.SetProgramVariable(nameof(Sync.syncSender), sender);
            sync.SetProgramVariable(nameof(Sync.syncThrottle), throttle);
            sync.SetProgramVariable(nameof(Sync.syncSteer), steer);
            sync.SetProgramVariable(nameof(Sync.syncBrake), brake);
            sync.SetProgramVariable(nameof(Sync.syncEngineRpm), engineRpm ?? (driver == Sync.NoPlayer ? 0f : Sync.IdleEngineRpm));
            sync.SetProgramVariable(nameof(Sync.incomingSendTime), sendTime);
            sync.SendCustomEvent(nameof(Sync._AcceptState));
        }

        private int Epoch => Read<int>(SyncUdon, nameof(Sync.epoch));

        private Collider[] PhysicsShapes => Read<Collider[]>(SyncUdon, nameof(Sync.physicsColliders));

        /// <summary>今の位置から離れた、置かれたかが分かる位置。</summary>
        private Vector3 Away(float distance)
        {
            return _vehicleRoot.transform.position + new Vector3(distance, 0f, distance);
        }

        private float DistanceTo(Vector3 position)
        {
            return Vector3.Distance(_vehicleRoot.transform.position, position);
        }

        private IEnumerator GiveOwnershipTo(VRCPlayerApi player)
        {
            Session.SetOwner(player, _vehicleRoot);
            yield return null;
        }

        /// <summary>
        /// 途中参加で、車両の Start より先に状態が届いた場合を作る（仕様書 0.6.2）。非アクティブの入れ物の中で複製して登録し、
        /// 車体と武器を owner のものにする。武器は別の所有権の領域なので、車体とは別に渡す。状態を入れてから <see cref="StartClone"/> で有効にする。
        /// </summary>
        private GameObject CloneBeforeStart(VRCPlayerApi owner)
        {
            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            _other = Object.Instantiate(_prefab, new Vector3(30f, SpawnHeight, 0f), Quaternion.identity, holder.transform);
            foreach (UdonBehaviour behaviour in _other.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }

            Session.SetOwner(owner, _other);
            Session.SetOwner(owner, YakimaTankRuntimeValues.FindBehaviour(_other, typeof(YakimaTankWeaponSync)).gameObject);
            return _other;
        }

        /// <summary>入れ物から外して有効にし、複製の Start と最初の Update を待つ。</summary>
        private IEnumerator StartClone()
        {
            GameObject holder = _other.transform.parent.gameObject;
            _other.transform.SetParent(null, true);
            Object.Destroy(holder);
            yield return null;
            yield return null;
        }

        /// <summary>複製の最初の位置から離れた、止まった車両を置く位置。高さは床に置いて落ち着いた車両と同じ（乗った後の物理で落ちない）。</summary>
        private Vector3 StoppedPosition => new Vector3(45f, _vehicleRoot.transform.position.y, 12f);

        private static readonly Quaternion StoppedRotation = Quaternion.Euler(0f, 30f, 0f);

        private const int StoppedEpoch = 3;

        [UnityTest]
        public IEnumerator Startの前に届いた車体の停止の状態をStartの後に使い送り直しがなくても受けた位置と向きと世代に置き続ける()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour sync = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Sync));
            Vector3 spawn = clone.transform.position;
            Vector3 stopped = StoppedPosition;

            InjectInto(sync, other.playerId, StoppedEpoch, Time.realtimeSinceStartup, stopped, StoppedRotation, Vector3.zero, true);
            Assert.That(Vector3.Distance(clone.transform.position, spawn), Is.LessThan(1e-3f), "Start の前に車体を動かした");

            yield return StartClone();
            float age = CallReturning<float>(sync, nameof(Sync._GetAge));
            int epoch = Read<int>(sync, nameof(Sync.epoch));
            string observed = $"（受けた位置から {Vector3.Distance(clone.transform.position, stopped):F3} m・世代 {epoch}・履歴の古さ {age:F2}）";
            Assert.That(age, Is.GreaterThanOrEqualTo(0f), "受けた状態が履歴にない" + observed);
            Assert.That(epoch, Is.EqualTo(StoppedEpoch), "受けた世代でない" + observed);
            for (int frame = 0; frame < 5; frame++)
            {
                Assert.That(Vector3.Distance(clone.transform.position, stopped), Is.LessThan(1e-3f), $"受けた停止の位置にない（{frame} フレーム目）");
                Assert.That(Quaternion.Angle(clone.transform.rotation, StoppedRotation), Is.LessThan(0.1f), $"受けた向きでない（{frame} フレーム目）");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator Startの前に新しい停止の状態の後で古い状態と不正な状態が届いても新しい状態を使う()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour sync = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Sync));
            Vector3 stopped = StoppedPosition;
            float now = Time.realtimeSinceStartup;

            InjectInto(sync, other.playerId, StoppedEpoch, now, stopped, StoppedRotation, Vector3.zero, true);
            InjectInto(sync, other.playerId, StoppedEpoch + 1, now - 0.5f, stopped + new Vector3(-20f, 0f, 0f), Quaternion.identity, Vector3.zero, true);
            InjectInto(sync, other.playerId, StoppedEpoch + 2, now + 0.5f, new Vector3(Sync.MaxPosition * 2f, 0f, 0f), Quaternion.identity, Vector3.zero, true);

            yield return StartClone();
            Assert.That(Vector3.Distance(clone.transform.position, stopped), Is.LessThan(1e-3f), "新しい停止の位置にない");
            Assert.That(Read<int>(sync, nameof(Sync.epoch)), Is.EqualTo(StoppedEpoch), "古い状態か不正な状態の世代を使った");
        }

        [UnityTest]
        public IEnumerator Startの前に届いた停止の状態の車両に乗ると受けた位置と向きから物理が始まり最初の位置へ飛ばない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour sync = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Sync));
            Vector3 spawn = clone.transform.position;
            Vector3 stopped = StoppedPosition;
            InjectInto(sync, other.playerId, StoppedEpoch, Time.realtimeSinceStartup, stopped, StoppedRotation, Vector3.zero, true);

            yield return StartClone();
            // 表示の位置だけを合わせる直し方では通らないように、乗る前に履歴があることも確かめる。乗った後の値と一緒に判定する。
            float age = CallReturning<float>(sync, nameof(Sync._GetAge));

            YakimaTankRuntimeValues.FindBehaviour(clone, typeof(YakimaTankBoarding)).SendCustomEvent("_interact");
            UdonBehaviour seat = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(YakimaTankSeat));
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!(Flag(seat, nameof(YakimaTankSeat.localSeated)) && Flag(sync, nameof(Sync.isOwnerMode))) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.True, "座れない（判定にならない）");
            Assert.That(Flag(sync, nameof(Sync.isOwnerMode)), Is.True, "乗っても車体の所有権を取らない（判定にならない）");
            var body = clone.GetComponent<Rigidbody>();
            int epoch = Read<int>(sync, nameof(Sync.epoch));
            string observed = $"（乗る前の履歴の古さ {age:F2}・世代 {epoch}・最初の位置から {Vector3.Distance(body.position, spawn):F3} m・" +
                              $"受けた位置から {Vector3.Distance(body.position, stopped):F3} m）";
            Assert.That(body.isKinematic, Is.False, "物理が始まらない" + observed);
            Assert.That(age, Is.GreaterThanOrEqualTo(0f), "乗る前に Start の前に届いた状態が履歴にない" + observed);
            Assert.That(Vector3.Distance(body.position, spawn), Is.GreaterThan(1f), "最初の位置へ飛んだ" + observed);
            Assert.That(epoch, Is.EqualTo(StoppedEpoch + 1), "受けた世代から進めていない" + observed);
            Assert.That(Vector3.Distance(body.position, stopped), Is.LessThan(0.05f), "受けた停止の位置から物理が始まらない" + observed);
            Assert.That(Quaternion.Angle(body.rotation, StoppedRotation), Is.LessThan(1f), "受けた向きから物理が始まらない" + observed);
        }

        [UnityTest]
        public IEnumerator Startの前に届いたオーナーでない人の状態はStartで使わずその人へ所有権が移ると使う()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi owner = Session.SpawnRemotePlayer("B");
            VRCPlayerApi next = Session.SpawnRemotePlayer("C");
            GameObject clone = CloneBeforeStart(owner);
            UdonBehaviour sync = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Sync));
            Vector3 stopped = StoppedPosition;
            InjectInto(sync, next.playerId, StoppedEpoch, Time.realtimeSinceStartup, stopped, StoppedRotation, Vector3.zero, true);

            yield return StartClone();
            Assert.That(Vector3.Distance(clone.transform.position, stopped), Is.GreaterThan(1f), "まだオーナーでない人の状態で置いた");

            Session.SetOwner(next, clone);
            yield return null;
            yield return null;
            Assert.That(Vector3.Distance(clone.transform.position, stopped), Is.LessThan(1e-3f), "所有権が来ても Start の前に届いた保留の状態に置かない");
        }

        [UnityTest]
        public IEnumerator Startの前にほかの人の状態が届いてもStartで自分がオーナーなら置いた位置から物理を始め後で所有権を渡しても古い状態を使わない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour sync = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Sync));
            Vector3 spawn = clone.transform.position;
            InjectInto(sync, other.playerId, StoppedEpoch, Time.realtimeSinceStartup, StoppedPosition, StoppedRotation, Vector3.zero, true);
            Session.SetOwner(Networking.LocalPlayer, clone);

            yield return StartClone();
            var body = clone.GetComponent<Rigidbody>();
            Assert.That(Flag(sync, nameof(Sync.isOwnerMode)), Is.True, "自分がオーナー（判定にならない）");
            Vector3 offset = body.position - spawn;
            Assert.That(new Vector2(offset.x, offset.z).magnitude, Is.LessThan(0.1f), "自分がオーナーなのにほかの人の状態の位置に置いた");

            Session.SetOwner(other, clone);
            yield return null;
            yield return null;
            Assert.That(Flag(sync, nameof(Sync.isOwnerMode)), Is.False, "所有権が移っていない（判定にならない）");
            Assert.That(CallReturning<float>(sync, nameof(Sync._GetAge)), Is.LessThan(0f), "捨てた Start の前の状態が履歴に入った");
            Assert.That(Vector3.Distance(clone.transform.position, StoppedPosition), Is.GreaterThan(1f), "捨てた Start の前の状態の位置に置いた");
        }

        [UnityTest]
        public IEnumerator 無人の直接入力は形式3で送らず有人で座った手動入力と回転数を同じ標本で送る()
        {
            yield return Place(withPlayer: true);
            UdonBehaviour sync = SyncUdon;
            SetInput(1f, 0.5f, 0f);
            _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.adoptedInputSource), YakimaTankVehicle.InputSourceDirect);
            sync.OnPreSerialization();
            Assert.That(Read<byte>(sync, nameof(Sync.syncFormat)), Is.EqualTo(Sync.SyncFormat), "形式3");
            Assert.That(Read<float>(sync, nameof(Sync.syncThrottle)), Is.EqualTo(0f), "無人のスロットルは送らない");
            Assert.That(Read<float>(sync, nameof(Sync.syncSteer)), Is.EqualTo(0f), "無人の操舵は送らない");
            Assert.That(Read<float>(sync, nameof(Sync.syncEngineRpm)), Is.EqualTo(0f), "無人の回転数は0");

            yield return Board();
            StopAdapters();
            SetControl(1f, YakimaTankControlState.GearForward, 0.25f, 0f);
            yield return ServeFor(0.5f);
            sync.OnPreSerialization();
            Assert.That(Read<int>(sync, nameof(Sync.syncDriver)), Is.EqualTo(Networking.LocalPlayer.playerId), "運転手");
            Assert.That(Read<float>(sync, nameof(Sync.syncThrottle)), Is.EqualTo(1f).Within(1e-4f), "採用したスロットル");
            Assert.That(Read<float>(sync, nameof(Sync.syncSteer)), Is.EqualTo(0.25f).Within(1e-4f), "採用した操舵");
            Assert.That(Read<float>(sync, nameof(Sync.syncEngineRpm)), Is.EqualTo(Sync.MaxEngineRpm).Within(1e-3f), "踏み始めの回転数");
        }

        [UnityTest]
        public IEnumerator 旧形式2の状態は使わず形式3で拡張値だけが壊れていれば基本状態と適用済み番号を受ける()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            yield return GiveOwnershipTo(other);
            UdonBehaviour sync = SyncUdon;
            float now = Time.realtimeSinceStartup;
            Vector3 first = Away(10f);
            Inject(other.playerId, 1, now, first, Quaternion.identity, new Vector3(0f, 0f, 2f), false,
                driver: other.playerId, throttle: 1f, engineRpm: Sync.MaxEngineRpm);
            yield return null;
            Assert.That(CallReturning<bool>(sync, nameof(Sync._HasPresentationEngineRpm)), Is.True, "有効な回転数（判定にならない）");
            int rejected = Read<int>(sync, nameof(Sync.rejectedCount));

            InjectInto(sync, other.playerId, 2, now + 0.1f, Away(20f), Quaternion.identity, Vector3.zero, true,
                driver: other.playerId, applied: 1, format: 2);
            yield return null;
            Assert.That(Read<int>(sync, nameof(Sync.rejectedCount)), Is.EqualTo(rejected + 1), "旧形式2は使わない");
            Assert.That(Read<int>(sync, nameof(Sync.epoch)), Is.EqualTo(1), "旧形式の世代を使った");

            Vector3 second = Away(5f);
            InjectInto(sync, other.playerId, 2, now + 0.2f, second, Quaternion.identity, new Vector3(0f, 0f, 2f), false,
                driver: other.playerId, applied: 1, throttle: float.NaN, engineRpm: 0f);
            yield return null;
            Assert.That(Read<int>(sync, nameof(Sync.epoch)), Is.EqualTo(2), "拡張値が壊れても基本状態を受ける");
            Assert.That(Read<int>(sync, nameof(Sync.resetApplied)), Is.EqualTo(1), "適用済みの番号も受ける");
            Assert.That(CallReturning<bool>(sync, nameof(Sync._HasPresentationEngineRpm)), Is.False,
                "前の回転数を引き継がず速度由来へ戻す");
            Assert.That(Read<int>(sync, nameof(Sync.driverId)), Is.EqualTo(other.playerId), "運転手は残る");
        }

        [UnityTest]
        public IEnumerator オーナーは走ると送る値がRigidbodyと一致し止まると停止の印を付けて送りその後は要求しない()
        {
            yield return Place(withPlayer: true);
            UdonBehaviour sync = SyncUdon;
            Assert.That(Read<bool>(sync, nameof(Sync.isOwnerMode)), Is.True, "ローカルのプレイヤー（マスター）がオーナー");
            yield return ServeFor(1f);
            int beforeDriving = Read<int>(sync, nameof(Sync.requestedCount));

            SetInput(1f, 0f, 0f);
            yield return ServeFor(1.5f);
            Assert.That(Read<int>(sync, nameof(Sync.requestedCount)) - beforeDriving, Is.GreaterThanOrEqualTo(5), "動いている間は送る間隔ごとに要求する");
            sync.OnPreSerialization();
            Assert.That(Vector3.Distance(Read<Vector3>(sync, nameof(Sync.syncPosition)), Body.position), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(Read<Quaternion>(sync, nameof(Sync.syncRotation)), Body.rotation), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(Read<Vector3>(sync, nameof(Sync.syncVelocity)), Body.velocity), Is.LessThan(1e-4f));
            Assert.That(Read<int>(sync, nameof(Sync.syncSender)), Is.EqualTo(Networking.LocalPlayer.playerId));
            Assert.That(Read<bool>(sync, nameof(Sync.syncStopped)), Is.False);

            SetInput(0f, 0f, 1f);
            yield return ServeFor(4f);
            Assert.That(Body.velocity.magnitude, Is.LessThan(Sync.MovingSpeed), "止まっていない（判定にならない）");
            Assert.That(Read<bool>(sync, nameof(Sync.syncStopped)), Is.True, "停止の印");
            Assert.That(Vector3.Distance(Read<Vector3>(sync, nameof(Sync.syncPosition)), Body.position), Is.LessThan(0.01f));
            int afterStop = Read<int>(sync, nameof(Sync.requestedCount));
            yield return ServeFor(1.5f);
            Assert.That(Read<int>(sync, nameof(Sync.requestedCount)), Is.EqualTo(afterStop), "止まった後は要求しない");
        }

        [UnityTest]
        public IEnumerator 止まった後に車体を0点05メートル以上ずらすと停止の印を付けてもう1回送りずらさなければ送らない()
        {
            yield return Place(withPlayer: true);
            UdonBehaviour sync = SyncUdon;
            yield return ServeFor(1.5f);
            Assert.That(Read<bool>(sync, nameof(Sync.syncStopped)), Is.True, "止まった状態を送っていない（判定にならない）");
            int stopped = Read<int>(sync, nameof(Sync.requestedCount));

            Body.position += new Vector3(0.02f, 0f, 0f);
            yield return ServeFor(1f);
            Assert.That(Read<int>(sync, nameof(Sync.requestedCount)), Is.EqualTo(stopped), "許容値より小さいずれでは送らない");

            Body.position += new Vector3(0.04f, 0f, 0f);
            yield return ServeFor(1f);
            Assert.That(Read<int>(sync, nameof(Sync.requestedCount)), Is.EqualTo(stopped + 1), "ずれたら 1 回だけ送る");
            Assert.That(Read<bool>(sync, nameof(Sync.syncStopped)), Is.True, "停止の印のまま");
            Assert.That(Vector3.Distance(Read<Vector3>(sync, nameof(Sync.syncPosition)), Body.position), Is.LessThan(0.01f));
        }

        [UnityTest]
        public IEnumerator 所有権がほかの人へ移るとkinematicで物理の形が無効になり走行の入力でも共通操作値でも動かない()
        {
            yield return Place(withPlayer: true);
            yield return GiveOwnershipTo(Session.SpawnRemotePlayer("B"));

            Assert.That(Read<bool>(SyncUdon, nameof(Sync.isOwnerMode)), Is.False);
            Assert.That(Body.isKinematic, Is.True);
            Assert.That(PhysicsShapes.All(c => !c.enabled), Is.True, "車体のコライダーと WheelCollider が無効");
            Assert.That(BoardingArea.enabled, Is.True, "乗車の判定（トリガー）は有効のまま");
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.hasAuthority)), Is.False);

            Vector3 start = _vehicleRoot.transform.position;
            SetInput(1f, 1f, 0f);
            _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.localDriverSeated), true);
            SetControl(1f, YakimaTankControlState.GearForward, 1f, 0f);
            yield return PhysicsSeconds(1f);
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, start), Is.LessThan(1e-3f));
        }

        [UnityTest]
        public IEnumerator オーナー以外では受けた状態を補間した位置に置き世代が変わると補間せずに置く()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi owner = Session.SpawnRemotePlayer("B");
            yield return GiveOwnershipTo(owner);
            int epoch = Epoch;
            Vector3 origin = Away(5f);
            var velocity = new Vector3(0f, 0f, 1f);

            // 最初の状態はすぐに置く。その後は、表示する時刻の前後の状態から補間する。
            float now = Time.realtimeSinceStartup;
            Inject(owner.playerId, epoch, now - 0.6f, origin, Quaternion.identity, velocity, false);
            yield return null;
            Assert.That(DistanceTo(origin), Is.LessThan(1e-3f), "最初の状態にすぐ置く");

            var times = new float[Sync.HistorySize];
            var positions = new Vector3[Sync.HistorySize];
            var rotations = new Quaternion[Sync.HistorySize];
            var velocities = new Vector3[Sync.HistorySize];
            var angulars = new Vector3[Sync.HistorySize];
            var stops = new bool[Sync.HistorySize];
            var throttles = new float[Sync.HistorySize];
            var steers = new float[Sync.HistorySize];
            var brakes = new float[Sync.HistorySize];
            var engineRpms = new float[Sync.HistorySize];
            var extensionValid = new bool[Sync.HistorySize];
            int count = Sync.PushHistory(times, positions, rotations, velocities, angulars, stops, throttles, steers, brakes, engineRpms, extensionValid,
                0, now - 0.6f, origin, Quaternion.identity, velocity, Vector3.zero, false, 0f, 0f, 0f, 0f, true);
            for (int index = 1; index <= 8; index++)
            {
                float time = now - 0.6f + index * Interval;
                Vector3 position = origin + velocity * (index * Interval);
                Inject(owner.playerId, epoch, time, position, Quaternion.identity, velocity, false);
                count = Sync.PushHistory(times, positions, rotations, velocities, angulars, stops, throttles, steers, brakes, engineRpms, extensionValid,
                    count, time, position, Quaternion.identity, velocity, Vector3.zero, false, 0f, 0f, 0f, 0f, true);
            }

            yield return null;
            float display = Sync.DisplayTime(Networking.SimulationTime(_vehicleRoot), Time.realtimeSinceStartup, Interval);
            Vector3 interpolated = Sync.SamplePosition(times, positions, velocities, stops, count, display, 0.25f);

            // 同じ世代の続きの標本を1フレームに入れたので、直前の表示との差が表示補正（#41 SPEC §1.5、段階2と3に共通）として残る。
            // 補正の中身に頼らない確かめ：素の補間の位置から、補正の上限を超えて離れない。
            Assert.That(Read<bool>(SyncUdon, HasCorrectionName), Is.True, "続きの標本で表示補正が残る");
            Assert.That(DistanceTo(interpolated), Is.LessThan(Sync.CorrectionMaxPosition + 0.02f), "素の補間の位置から補正の上限までしか離れない");

            // 残っている補正の分を足すと、補間の位置に重なる。補正そのものも上限まで。
            Vector3 correction = Read<Vector3>(SyncUdon, CorrectionPositionName);
            Assert.That(correction.magnitude, Is.LessThanOrEqualTo(Sync.CorrectionMaxPosition + 1e-4f), "表示補正は上限まで");
            Vector3 expected = interpolated + correction * Sync.CorrectionFactor(Time.realtimeSinceStartup - Read<float>(SyncUdon, CorrectionTimeName));
            Assert.That(DistanceTo(expected), Is.LessThan(0.02f), "表示する時刻の補間の位置");

            Vector3 jumped = Away(30f);
            Inject(owner.playerId, epoch + 1, now + 1f, jumped, Quaternion.identity, Vector3.zero, false);
            yield return null;
            Assert.That(DistanceTo(jumped), Is.LessThan(1e-3f), "世代が変わったら補間せずに置く");
        }

        [UnityTest]
        public IEnumerator 停止の状態が所有権の移動より先に届くとその場では置かずその人へ移すと置き今のオーナーの古い状態を間に入れても同じ()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi current = Session.SpawnRemotePlayer("B");
            VRCPlayerApi next = Session.SpawnRemotePlayer("C");
            yield return GiveOwnershipTo(current);
            float now = Time.realtimeSinceStartup;
            Vector3 held = Away(10f);

            Inject(next.playerId, Epoch + 1, now, held, Quaternion.identity, Vector3.zero, true);
            Vector3 older = Away(-10f);
            Inject(current.playerId, Epoch, now - 0.5f, older, Quaternion.identity, Vector3.zero, true);
            yield return null;
            Assert.That(DistanceTo(held), Is.GreaterThan(1f), "まだオーナーでない人の状態は置かない");
            Assert.That(DistanceTo(older), Is.LessThan(1e-3f), "今のオーナーの状態は使う（判定にならない）");

            yield return GiveOwnershipTo(next);
            yield return null;
            Assert.That(DistanceTo(held), Is.LessThan(1e-3f), "所有権が来たら保留の状態に置く");
        }

        [UnityTest]
        public IEnumerator 続けて所有権が移るとBへの通知ではCの状態を使わずCへの通知で使い巻き戻らない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            VRCPlayerApi c = Session.SpawnRemotePlayer("C");
            yield return GiveOwnershipTo(a);
            float now = Time.realtimeSinceStartup;
            Vector3 fromC = Away(10f);
            Vector3 start = _vehicleRoot.transform.position;

            // A → B → C と移り、C の停止の状態・B への通知・C への通知の順に届く。
            Inject(c.playerId, Epoch + 2, now - 1f, fromC, Quaternion.identity, Vector3.zero, true);
            yield return GiveOwnershipTo(b);
            yield return null;
            Assert.That(DistanceTo(fromC), Is.GreaterThan(1f), "B への通知では C の状態を使わない");

            // C の状態より古い A の状態を、C への通知の前に保留しておく。
            Inject(a.playerId, Epoch + 1, now - 1.1f, start, Quaternion.identity, Vector3.zero, true);
            yield return GiveOwnershipTo(c);
            yield return null;
            Assert.That(DistanceTo(fromC), Is.LessThan(1e-3f), "C への通知で C の状態を使う");

            // 今のオーナーでない人（B）の新しい状態では動かない。A に所有権が移っても、使った状態より古い A の保留で巻き戻らない。
            Inject(b.playerId, Epoch + 3, now + 1f, start, Quaternion.identity, Vector3.zero, true);
            yield return null;
            Assert.That(DistanceTo(fromC), Is.LessThan(1e-3f), "オーナーでない人の状態で動いた");
            yield return GiveOwnershipTo(a);
            yield return null;
            Assert.That(DistanceTo(fromC), Is.LessThan(1e-3f), "使った状態より古い保留で巻き戻った");
        }

        [UnityTest]
        public IEnumerator 所有権を取り戻すと最新の状態から物理が始まり世代が進む()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            yield return GiveOwnershipTo(other);
            int epoch = Epoch;
            Vector3 latest = Away(6f);
            Inject(other.playerId, epoch, Time.realtimeSinceStartup, latest, Quaternion.Euler(0f, 30f, 0f), Vector3.zero, true);
            yield return null;

            yield return GiveOwnershipTo(Networking.LocalPlayer);

            Assert.That(Read<bool>(SyncUdon, nameof(Sync.isOwnerMode)), Is.True);
            Assert.That(Body.isKinematic, Is.False);
            Assert.That(PhysicsShapes.All(c => c.enabled), Is.True);
            Assert.That(Epoch, Is.EqualTo(epoch + 1), "世代が進む");
            Assert.That(Vector3.Distance(Body.position, latest), Is.LessThan(0.05f), "最新の状態の位置から物理が始まる");
            Assert.That(Quaternion.Angle(Body.rotation, Quaternion.Euler(0f, 30f, 0f)), Is.LessThan(1f));
        }

        [UnityTest]
        public IEnumerator 乗ると所有権を取って入力が有効になり運転手が同期変数に入り座ったまま所有権が移ると降ろされる()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            yield return GiveOwnershipTo(other);
            Assert.That(Read<bool>(SyncUdon, nameof(Sync.isOwnerMode)), Is.False, "乗る前はオーナーでない（判定にならない）");

            yield return Board();
            yield return null;
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            Assert.That(Read<bool>(SyncUdon, nameof(Sync.isOwnerMode)), Is.True, "座ったら所有権を取る");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.waitingOwnership)), Is.False);
            Assert.That(Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), Is.True, "所有権が来たら入力が有効");
            int local = Networking.LocalPlayer.playerId;
            Serve();
            Assert.That(Read<int>(SyncUdon, nameof(Sync.syncDriver)), Is.EqualTo(local), "運転手が同期変数に入る");

            yield return GiveOwnershipTo(other);
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "座ったまま所有権が移ったら降ろす");
            Assert.That(Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), Is.False);
        }

        [UnityTest]
        public IEnumerator 自分がオーナーになると保留をすべて捨てその後に所有権が移っても捨てた保留を使わない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi current = Session.SpawnRemotePlayer("B");
            VRCPlayerApi next = Session.SpawnRemotePlayer("C");
            yield return GiveOwnershipTo(current);
            Vector3 held = Away(10f);
            Inject(next.playerId, Epoch + 1, Time.realtimeSinceStartup, held, Quaternion.identity, Vector3.zero, true);
            int rejected = Read<int>(SyncUdon, nameof(Sync.rejectedCount));

            yield return GiveOwnershipTo(Networking.LocalPlayer);
            Assert.That(Read<int>(SyncUdon, nameof(Sync.rejectedCount)), Is.EqualTo(rejected + 1), "捨てた保留を数える");

            yield return GiveOwnershipTo(next);
            yield return null;
            Assert.That(DistanceTo(held), Is.GreaterThan(1f), "自分がオーナーのときに捨てた保留で置いた");
        }

        [UnityTest]
        public IEnumerator 所有権を待つ間に乗り直すと前の乗車の確かめでは降ろさず今の待ちで所有権が来なければ降ろす()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));

            // ClientSim では所有権がすぐに来て待ちにならないので、乗り直して待ちの確かめが 2 つ残った状態を作る。
            int checks = Read<int>(seat, nameof(YakimaTankSeat.ownershipChecks));
            seat.SetProgramVariable(nameof(YakimaTankSeat.waitingOwnership), true);
            seat.SetProgramVariable(nameof(YakimaTankSeat.ownershipWaits), checks + 2);

            seat.SendCustomEvent(nameof(YakimaTankSeat._CheckOwnershipTimeout));
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.True, "前の乗車の待ちの確かめで降ろした");

            seat.SendCustomEvent(nameof(YakimaTankSeat._CheckOwnershipTimeout));
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "今の待ちで所有権が来ないのに降ろさない");
            Assert.That(Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), Is.False);
        }

        [UnityTest]
        public IEnumerator 所有権を待つ間もジャンプの入力で降りその後の待ちの確かめでは何も起きない()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));

            // ClientSim では所有権がすぐに来て待ちにならないので、待ちの状態（運転手なし・入力が無効・待ちの確かめが 1 つ残る）を作る。
            int checks = Read<int>(seat, nameof(YakimaTankSeat.ownershipChecks));
            seat.SetProgramVariable(nameof(YakimaTankSeat.waitingOwnership), true);
            seat.SetProgramVariable(nameof(YakimaTankSeat.ownershipWaits), checks + 1);
            SyncUdon.SetProgramVariable(nameof(Sync.driverId), Sync.NoPlayer);
            StopAdapters();
            _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.localDriverSeated), false);

            Jump(true);
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "所有権を待つ間にジャンプで降りられない");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.waitingOwnership)), Is.False);
            Assert.That(Read<int>(SyncUdon, nameof(Sync.driverId)), Is.EqualTo(Sync.NoPlayer), "待つ間に降りたのに運転手が入った");
            Assert.That(BoardingArea.enabled, Is.True, "降りたのに乗車の判定が戻らない");

            seat.SendCustomEvent(nameof(YakimaTankSeat._CheckOwnershipTimeout));
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False);
            Assert.That(BoardingArea.enabled, Is.True, "降りた後の待ちの確かめで乗車の判定が変わった");
        }

        [UnityTest]
        public IEnumerator 座席の出入りの通知がなくても同期した運転手がいる間は乗車の判定が無効で運転手がいなくなると戻る()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi driver = Session.SpawnRemotePlayer("B");
            yield return GiveOwnershipTo(driver);
            Assert.That(BoardingArea.enabled, Is.True, "運転手がいないのに判定が無効（判定にならない）");
            Vector3 position = _vehicleRoot.transform.position;
            Quaternion rotation = _vehicleRoot.transform.rotation;
            float now = Time.realtimeSinceStartup;

            Inject(driver.playerId, Epoch, now, position, rotation, Vector3.zero, true, driver.playerId);
            yield return null;
            Assert.That(BoardingArea.enabled, Is.False, "途中で入った人の画面で、同期した運転手で無効にならない");

            Inject(driver.playerId, Epoch, now + Interval, position, rotation, Vector3.zero, true);
            yield return null;
            Assert.That(BoardingArea.enabled, Is.True, "運転手がいなくなっても戻らない");
        }

        [UnityTest]
        public IEnumerator 再適用で送る間隔と先読みの上限が同期のUdonに入る()
        {
            yield return Place();

            YakimaTankPlayTuning.Reapply(_vehicle, Working(w =>
            {
                w.sendInterval = 0.2f;
                w.maxExtrapolation = 0.4f;
            }));

            Assert.That(SyncUdon.GetProgramVariable(nameof(Sync.sendInterval)), Is.EqualTo(0.2f));
            Assert.That(SyncUdon.GetProgramVariable(nameof(Sync.maxExtrapolation)), Is.EqualTo(0.4f));
        }

        [UnityTest]
        public IEnumerator 直接の再適用と出し直しでも別の出力の作業値や車両を拒む()
        {
            yield return Place();
            YakimaTankSetupSettingsV0_8 fire = FireSettings();
            var otherPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(fire.outputPrefabPath);
            Assert.That(otherPrefab, Is.Not.Null.And.Not.EqualTo(_prefab));
            float mass = Body.mass;
            var wrong = Working(w =>
            {
                w.outputPrefabPath = fire.outputPrefabPath;
                w.mass = mass + 1000f;
            });
            Assert.Throws<InvalidOperationException>(() => YakimaTankPlayTuning.Reapply(_vehicle, wrong));
            Assert.Throws<InvalidOperationException>(() => YakimaTankPlayTuning.Respawn(_vehicleRoot, otherPrefab, wrong));
            Assert.Throws<InvalidOperationException>(() => YakimaTankPlayTuning.Respawn(_vehicleRoot, _prefab, wrong));
            Assert.Throws<InvalidOperationException>(() => YakimaTankPlayTuning.Respawn(null, _prefab, wrong));
            Assert.That(YakimaTankPlayTuning.ReapplyFor(_settings, _vehicle, wrong), Is.Not.Null);
            Assert.That(YakimaTankPlayTuning.RespawnFor(_settings, _vehicle, wrong, out GameObject replacement), Is.Not.Null);
            Assert.That(replacement, Is.Null);
            yield return null;
            Assert.That(Body.mass, Is.EqualTo(mass));
            Assert.That(Vehicles(), Has.Length.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator 設定と車両が対応しないと再適用も出し直しも何もせずに理由を返す()
        {
            yield return Place();
            Assert.That(YakimaTankPlayTuning.TargetProblem(_vehicle, _settings), Is.Null, "対応する設定と車両で止まる（判定にならない）");
            YakimaTankSetupSettingsV0_8 fire = FireSettings();
            _other = YakimaTankPlayTuning.Spawn(AssetDatabase.LoadAssetAtPath<GameObject>(fire.outputPrefabPath),
                new Vector3(30f, SpawnHeight, 0f), Quaternion.identity);
            UdonBehaviour otherVehicle = YakimaTankRuntimeValues.FindVehicle(_other);
            Assert.That(YakimaTankPlayTuning.TargetProblem(otherVehicle, fire), Is.Null, "2 台目が自分の設定で止まる（判定にならない）");
            GameObject root = _vehicleRoot;
            float mass = Body.mass;

            Assert.That(YakimaTankPlayTuning.ReapplyFor(fire, _vehicle, Working(w => w.mass = mass + 1000f)), Is.Not.Null, "別の設定で再適用した");
            Assert.That(YakimaTankPlayTuning.ReapplyFor(_settings, otherVehicle, Working(w => w.mass = mass + 1000f)), Is.Not.Null, "別の設定の車両に再適用した");
            Assert.That(YakimaTankPlayTuning.ReapplyFor(Working(_ => { }), _vehicle, Working(w => w.mass = mass + 1000f)), Is.Not.Null,
                "保存していない（生成の記録と結べない）設定で再適用した");
            Assert.That(YakimaTankPlayTuning.RespawnFor(fire, _vehicle, Working(_ => { }), out GameObject respawned), Is.Not.Null, "別の設定で出し直した");
            Assert.That(respawned, Is.Null);
            Assert.That(YakimaTankPlayTuning.RespawnFor(_settings, otherVehicle, Working(_ => { }), out respawned), Is.Not.Null, "別の設定の車両を出し直した");
            Assert.That(respawned, Is.Null);
            yield return PhysicsSeconds(0.5f);

            Assert.That(root != null && _other != null, Is.True, "止まったのに車両が消えた");
            Assert.That(Vehicles(), Has.Length.EqualTo(2), "止まったのに車両が増えたか減った");
            Assert.That(Body.mass, Is.EqualTo(mass), "止まったのに値が書かれた");
            Assert.That(_other.GetComponent<Rigidbody>().mass, Is.Not.EqualTo(mass + 1000f), "止まったのに別の設定の車両に値が書かれた");
        }

        [UnityTest]
        public IEnumerator 出し直すとシーンの車両の一覧の同じ番号が新しい車両を指し新しい車両は一覧と番号を知る()
        {
            yield return Place();
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), _vehicleRoot.transform.rotation);
            UdonBehaviour otherSync = YakimaTankRuntimeValues.FindBehaviour(_other, typeof(Sync));
            UdonBehaviour registry = SpawnRegistry(_other, _vehicleRoot).GetComponent<UdonBehaviour>();
            yield return null;
            Assert.That(SyncUdon.GetProgramVariable(nameof(Sync.registry)), Is.SameAs(registry), "出し直す前に一覧を知らない（判定にならない）");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.vehicleIndex)), Is.EqualTo(1), "出し直す前の番号が違う（判定にならない）");
            UdonBehaviour oldSync = SyncUdon;

            Assert.That(YakimaTankPlayTuning.RespawnFor(_settings, _vehicle, Working(_ => { }), out GameObject respawned), Is.Null);
            _vehicleRoot = respawned;
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return PhysicsSeconds(1f);

            Assert.That(oldSync == null, Is.True, "前の車両が残っている（判定にならない）");
            var list = (Array)registry.GetProgramVariable(nameof(YakimaTankVehicleRegistry.vehicles));
            Assert.That(list, Has.Length.EqualTo(2), "一覧の数が変わった");
            Assert.That(list.GetValue(1), Is.SameAs(SyncUdon), "一覧の同じ番号が新しい車両を指していない");
            Assert.That(list.GetValue(0), Is.SameAs(otherSync), "ほかの車両の項目が変わった");
            Assert.That(SyncUdon.GetProgramVariable(nameof(Sync.registry)), Is.SameAs(registry), "新しい車両が一覧を知らない");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.vehicleIndex)), Is.EqualTo(1), "新しい車両の番号が一覧の番号と違う");
        }

        private GameObject SpawnRegistry(params GameObject[] vehicles)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RegistryPrefabPath);
            Assert.That(prefab, Is.Not.Null, "シーンの車両の一覧の Prefab がない");
            GameObject registry = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity);
            UdonBehaviour udon = registry.GetComponent<UdonBehaviour>();
            Type type = udon.GetProgramVariableType(nameof(YakimaTankVehicleRegistry.vehicles));
            Array list = Array.CreateInstance(type.GetElementType(), vehicles.Length);
            for (int index = 0; index < vehicles.Length; index++)
            {
                list.SetValue(YakimaTankRuntimeValues.FindBehaviour(vehicles[index], typeof(Sync)), index);
            }

            udon.SetProgramVariable(nameof(YakimaTankVehicleRegistry.vehicles), list);
            return registry;
        }
    }
}
