using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 車体の同期（ADR 0009）。オーナーだけが物理を計算し、送る直前に Rigidbody の状態を同期変数に入れる。全車両リセットの適用済みの番号（#7）も同じ送信で送る。
    /// オーナー以外は、受けた状態を送った時刻つきの履歴にため、表示する時刻の前後から補間して車体を置く（物理の形は無効）。
    /// 車両同士の簡易衝突（仕様書 0.4.0）も受け持つ。相手の履歴を持つのがここなので、接触用の姿勢と速度の変化をここで求め、車両が速度に足す。
    /// 同期形式3（#41 段階2、ADR 0012）では、有人車両の採用入力（スロットル・操舵・ブレーキ）と表示用エンジン回転数を車体と同じ標本で送る。
    /// 拡張値だけが壊れていれば基本状態と適用済みの番号は受け付け、入力予測と回転数による音だけを止める（RF-08）。
    /// 入力予測は表示の外挿区間だけに使い、接触・所有権の引き継ぎ・履歴へは予測値を入れない。
    /// 計算は静的な関数に分けて EditMode で確かめる。
    /// 内部の責任（3A-5、Behaviour は増やさない。コンポーネント分割は負荷実測の後に判断する）：
    /// 送信（_UpdateOwner・_CaptureSendSample）／受信の検査（ClassifyState）／保留（_StoreHeldSample・_UseHeldSampleFor、Start 前の候補も同じ標本）／
    /// 履歴（_AddSampleToHistory。検査済みの標本だけが入る）／補間（_InterpolatedPosition・_InterpolatedRotation。表示する時刻で読む）／
    /// 接触（_UpdateContactPose・_ContactVelocityChange。今の時刻で読む）。補間と接触は履歴を読むだけで、予測値を履歴へ戻さない。
    /// 標本は（世代・送った時刻・位置・向き・速度・角速度・停止の印・運転手・適用済みの番号・スロットル・操舵・ブレーキ・回転数・拡張値の有効性）の一組で、保留・Start 前・履歴で同じ並びを使う。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class YakimaTankVehicleSync : UdonSharpBehaviour
    {
        /// <summary>3 は #41 段階2の形式。2 の項目を保ち、末尾に採用入力3値と表示用エンジン回転数を足した。旧形式とは混ぜて使わない。</summary>
        public const byte SyncFormat = 3;

        /// <summary>有人で稼働中の表示用エンジン回転数の範囲（rpm）。無人・破壊中は 0。実際のエンジン回転数ではない。</summary>
        public const float IdleEngineRpm = 800f;
        public const float MaxEngineRpm = 3200f;

        /// <summary>新しい標本を受けたときの表示補正の上限と時定数（#41 SPEC §1.5）。大きなずれは補正せず基準へ戻す。</summary>
        public const float CorrectionMaxPosition = 0.10f;
        public const float CorrectionMaxAngle = 3f;
        public const float CorrectionLargePosition = 0.75f;
        public const float CorrectionLargeAngle = 15f;
        public const float CorrectionResponseSeconds = 0.08f;
        public const int NoPlayer = -1;
        public const int HistorySize = 8;
        public const int HoldSize = 4;

        /// <summary>動いているとみなす速さ（m/s）と旋回の速さ（度/秒）。見た目でほとんど分からない動きを「止まっている」に入れる。</summary>
        public const float MovingSpeed = 0.05f;
        public const float MovingTurnRate = 2f;

        /// <summary>動いていない状態がこれだけ続いたら止まったとみなす（秒）。止まりかけの揺れで送り始めと停止を繰り返さない。</summary>
        public const float StopDelay = 0.5f;

        /// <summary>止まった後に、最後に送れた位置・向きからこれだけずれたら送り直す（m・度）。</summary>
        public const float DriftDistance = 0.05f;
        public const float DriftAngle = 1f;

        /// <summary>受けてからこれを過ぎた保留は使わない（秒）。</summary>
        public const float HoldLifetime = 5f;

        /// <summary>壊れた値だけを弾く上限。ワールドの大きさと戦車の動きより十分に大きい。</summary>
        public const float MaxPosition = 100000f;
        public const float MaxSpeed = 100f;
        public const float MaxAngularSpeed = 20f;
        public const float RotationTolerance = 0.01f;

        /// <summary>SimulationTime から求めた遅れがこの範囲の外なら、時間軸が違うとみなす（秒）。</summary>
        public const float MaxSimulationDelay = 2f;

        public const int StateUse = 0;
        public const int StateHold = 1;
        public const int StateReject = 2;

        public const int SendNone = 0;
        public const int SendMoving = 1;
        public const int SendStop = 2;

        /// <summary>停止の印のない相手の状態が、これより古ければ接触を計算しない（秒）。</summary>
        public const float ContactMaxAge = 1f;

        public const int ContactNone = 0;
        public const int ContactUse = 1;
        public const int ContactStale = 2;

        private const float InputDeadZone = 0.01f;

        [Header("同期（Play 中に再適用できる）")]
        [Tooltip("動いている間に送る間隔（秒）")]
        public float sendInterval = 0.1f;

        [Tooltip("新しい状態が届かないときに、速度で先へ進めて見せる上限（秒）")]
        public float maxExtrapolation = 0.25f;

        [Header("接触（Play 中に再適用できる）")]
        [Tooltip("相手へ寄る速さを消す速さ（1/秒）")]
        public float contactStopRate = 10f;

        [Tooltip("重なりの深さあたりの押し返す加速（1/秒²）")]
        public float contactPushStrength = 20f;

        [Tooltip("押し返す加速の上限（m/s²）")]
        public float contactMaxPushAcceleration = 5f;

        [Header("生成で決まる値")]
        public YakimaTankVehicle vehicle;
        public YakimaTankSeat seat;

        /// <summary>この車両の武器。命中の申告を受けた生存の状態が、撃った車両の武器のオーナーとダメージを一覧から引く。</summary>
        public YakimaTankWeaponSync weapon;
        public Rigidbody body;

        /// <summary>接触に使う車体の箱。</summary>
        public BoxCollider bodyCollider;

        /// <summary>オーナー以外の画面で無効にする物理の形（車体のコライダーと WheelCollider）。乗車の判定は含めない。</summary>
        public Collider[] physicsColliders = new Collider[0];

        /// <summary>左右の履帯の中心の間隔の半分（m）。生成が表示側と同じ値を渡し、所有側の表示用回転数の計算に使う。</summary>
        public float halfTrackWidth;

        /// <summary>表示用回転数の速度由来負荷が最大になる左右の速さの平均（m/s）。設定の engineFullLoadSpeed と同じ値を受ける。</summary>
        public float engineFullLoadSpeed = 4f;

        [Header("同期変数")]
        [UdonSynced] public byte syncFormat = SyncFormat;
        [UdonSynced] public int syncEpoch;
        [UdonSynced] public Vector3 syncPosition;
        [UdonSynced] public Quaternion syncRotation = Quaternion.identity;
        [UdonSynced] public Vector3 syncVelocity;
        [UdonSynced] public Vector3 syncAngularVelocity;
        [UdonSynced] public bool syncStopped;
        [UdonSynced] public int syncDriver = NoPlayer;
        [UdonSynced] public int syncSender = NoPlayer;

        /// <summary>この領域が最後に適用した全体の要求番号（#7 の R）。姿勢と同じ送信で送る。既定値の -1 は、オーナーが一度も送っていない。</summary>
        [UdonSynced] public int syncResetApplied = YakimaTankResetController.Unknown;

        /// <summary>形式3の拡張値。有人車両の採用入力と表示用エンジン回転数。無人車両では4値とも 0（D9-A。Bot の入力は送らない）。</summary>
        [UdonSynced] public float syncThrottle;
        [UdonSynced] public float syncSteer;
        [UdonSynced] public float syncBrake;
        [UdonSynced] public float syncEngineRpm;

        /// <summary>受けた状態の送った時刻（受ける側の Time.realtimeSinceStartup の軸）。OnDeserialization が入れる。</summary>
        public float incomingSendTime;

        /// <summary>最後に送れた状態の大きさ（バイト。VRChat が知らせる値）。デバッグ UI が出す。</summary>
        public int lastSentBytes;

        [Header("状態（実行中に変わる）")]
        public bool isOwnerMode;
        public int ownerId = NoPlayer;
        public int driverId = NoPlayer;
        public int epoch;
        public int requestedCount;
        public int sentCount;
        public int rejectedCount;
        public YakimaTankVehicleRegistry registry;

        /// <summary>シーンの車両の一覧の中の番号。一覧がなければ -1。</summary>
        public int vehicleIndex = -1;

        /// <summary>デバッグ UI：直前の物理の更新で重なっていた相手の数と、状態が古くて打ち切った相手の数（オーナーだけ）。</summary>
        public int contactCount;
        public int contactCutoffCount;

        /// <summary>直前の物理の更新で押し返された加速（上限で切った後、m/s²）。車両が、押されている間に車輪の張り付きを外すのに読む。</summary>
        public Vector3 contactPush;

        /// <summary>受付から知らされた最新の R。同期しない（受付の R から各端末が知る）。</summary>
        [Header("全体リセット（#7。実行中に変わる）")]
        public int resetRequest;

        /// <summary>この領域が適用を終えた R。ほかの人は受けた値。-1 は未知（状態を受けていない）で、完了に数えない。</summary>
        public int resetApplied = YakimaTankResetController.Unknown;

        /// <summary>適用を始めた R。同じ R で初期化を 2 回呼ばないために覚える。</summary>
        public int resetApplying = YakimaTankResetController.Unknown;

        /// <summary>適用を始めた数（テストと確かめ用）。</summary>
        public int resetStarts;

        [Header("接触用の姿勢（実行中に変わる。相手が読む）")]
        public Vector3 contactBoxCenter;
        public Quaternion contactBoxRotation = Quaternion.identity;
        public Vector3 contactVelocity;
        public Vector3 contactBoxHalf;
        public float contactRadius;

        private bool _started;

        // 状態の基準の由来（#6 P1-1。YakimaTankResetController の Baseline…）と、Start の前にほかの人の状態か所有権の通知が届いた印。同期しない。
        private int _baseline = YakimaTankResetController.BaselineUnknown;
        private bool _foreignBeforeStart;
        private RigidbodyInterpolation _ownerInterpolation = RigidbodyInterpolation.None;

        // 接触：ルートから見た車体の箱の中心と向き（始まるときに覚える）
        private bool _hasBox;
        private Vector3 _boxLocalCenter;
        private Quaternion _boxLocalRotation = Quaternion.identity;

        // 送信（Send）
        private float _stillTime;
        private bool _stopSent;
        private bool _pendingSend;
        private bool _awaitingSerialization;
        private float _lastRequestTime = float.NegativeInfinity;
        private bool _hasSent;
        private Vector3 _sentPosition;
        private Quaternion _sentRotation = Quaternion.identity;

        // 履歴（History。検査済みの標本だけ）
        private float _lastUsedTime = float.NegativeInfinity;
        private int _historyEpoch;

        // 最後に使った標本を送った人。_historyEpoch と組で、同じ人の戻った世代を見分ける。
        private int _acceptedSender = NoPlayer;

        // 自分が最後に送った世代。世代の低い人から所有権を取り戻しても、受け手から見た自分の世代を戻さないために覚える。
        private int _lastOwnEpoch;

        // 最新の標本を使ったときに、まだ外挿の区間の中だったか（PredictionFresh）。
        private bool _latestFresh;
        private bool _snapNext = true;
        private int _historyCount;
        private float[] _historyTimes = new float[HistorySize];
        private Vector3[] _historyPositions = new Vector3[HistorySize];
        private Quaternion[] _historyRotations = new Quaternion[HistorySize];
        private Vector3[] _historyVelocities = new Vector3[HistorySize];
        private Vector3[] _historyAngulars = new Vector3[HistorySize];
        private bool[] _historyStops = new bool[HistorySize];
        private float[] _historyThrottles = new float[HistorySize];
        private float[] _historySteers = new float[HistorySize];
        private float[] _historyBrakes = new float[HistorySize];
        private float[] _historyEngineRpms = new float[HistorySize];
        private bool[] _historyExtensionValid = new bool[HistorySize];

        // 保留（Hold。送った人ごとに最新の標本 1 つ）
        private int _holdCount;
        private int[] _holdSenders = new int[HoldSize];
        private float[] _holdReceived = new float[HoldSize];
        private float[] _holdTimes = new float[HoldSize];
        private int[] _holdEpochs = new int[HoldSize];
        private Vector3[] _holdPositions = new Vector3[HoldSize];
        private Quaternion[] _holdRotations = new Quaternion[HoldSize];
        private Vector3[] _holdVelocities = new Vector3[HoldSize];
        private Vector3[] _holdAngulars = new Vector3[HoldSize];
        private bool[] _holdStops = new bool[HoldSize];
        private int[] _holdDrivers = new int[HoldSize];
        private int[] _holdResetApplied = new int[HoldSize];
        private float[] _holdThrottles = new float[HoldSize];
        private float[] _holdSteers = new float[HoldSize];
        private float[] _holdBrakes = new float[HoldSize];
        private float[] _holdEngineRpms = new float[HoldSize];
        private bool[] _holdExtensionValid = new bool[HoldSize];

        // Start の前に届いた標本（仕様書 0.6.2 の 1.3）。印と、受けた時点のオーナーの最新の候補 1 つ。ほかの人の標本は保留に置く。
        private bool _earlyReceived;
        private bool _hasEarlyState;
        private int _earlySender = NoPlayer;
        private float _earlyReceivedTime;
        private float _earlyTime;
        private int _earlyEpoch;
        private Vector3 _earlyPosition;
        private Quaternion _earlyRotation = Quaternion.identity;
        private Vector3 _earlyVelocity;
        private Vector3 _earlyAngular;
        private bool _earlyStopped;
        private int _earlyDriver = NoPlayer;
        private int _earlyResetApplied = YakimaTankResetController.Unknown;
        private float _earlyThrottle;
        private float _earlySteer;
        private float _earlyBrake;
        private float _earlyEngineRpm;
        private bool _earlyExtensionValid;

        // 所有側で今の拡張値を求めた結果（送信と所有側の音で共用する一時値）。
        private float _ownerThrottle;
        private float _ownerSteer;
        private float _ownerBrake;
        private float _ownerEngineRpm;

        // 表示補正（#41 SPEC §1.5）。新しい標本の基準と直前の表示の差を、短い時定数で消す。接触と履歴には使わない。
        private bool _hasCorrection;
        private Vector3 _correctionPosition;
        private Quaternion _correctionRotation = Quaternion.identity;
        private float _correctionTime = float.NegativeInfinity;

        private void Start()
        {
            if (Utilities.IsValid(body))
            {
                _ownerInterpolation = body.interpolation;
            }

            _RememberBox();
            _started = true;
            _RefreshOwner();
            if (_IsLocalOwner())
            {
                if (_hasEarlyState)
                {
                    rejectedCount++;
                }

                _hasEarlyState = false;
                _earlyReceived = false;
                _BecomeOwner(false);
            }
            else
            {
                _BecomeRemote();
                if (_earlyReceived)
                {
                    _AcceptState();
                }
            }

            SendCustomEventDelayedSeconds(nameof(_WarnIfNoRegistry), 2f);
        }

        /// <summary>
        /// ルートから見た車体の箱を覚える。接触用の姿勢（Rigidbody の値や先読みした状態）に掛けて、箱の位置と向きを求める。
        /// 表示の Transform から求めない。オーナー以外の画面の表示は送る間隔の 2 倍ほど前の姿勢で、接触は今の時刻に近づけた姿勢を使うため。
        /// </summary>
        private void _RememberBox()
        {
            if (!Utilities.IsValid(bodyCollider) || !Utilities.IsValid(body))
            {
                return;
            }

            Transform root = body.transform;
            Transform box = bodyCollider.transform;
            Quaternion inverse = Quaternion.Inverse(root.rotation);
            _boxLocalCenter = inverse * (box.TransformPoint(bodyCollider.center) - root.position);
            _boxLocalRotation = inverse * box.rotation;
            contactBoxHalf = Vector3.Scale(bodyCollider.size, box.lossyScale) * 0.5f;
            contactRadius = contactBoxHalf.magnitude;
            _hasBox = true;
        }

        public void _WarnIfNoRegistry()
        {
            if (!Utilities.IsValid(registry))
            {
                Debug.LogWarning("[YakimaTank] シーンの車両の一覧がありません。同じ人が持つ車両同士が当たります。セットアップウィンドウの「シーンの車両一覧を更新」で作ってください。", this);
            }
        }

        /// <summary>シーンの車両の一覧が、始まるときに自分と、一覧の中の番号（シーンの中の車両の番号。どのクライアントでも同じ）を知らせる。</summary>
        public void _SetRegistry(YakimaTankVehicleRegistry value, int index)
        {
            registry = value;
            vehicleIndex = index;
            if (isOwnerMode)
            {
                _ApplyIgnores();
            }
        }

        /// <summary>
        /// 物理の形が有効なほかの車両と、全部のコライダーの当たりを外す。持ち主が違う車両は相手の物理の形が無効なので外さなくても当たらないが、
        /// 持ち主ごとに組み合わせを選び直すと、所有権が移るたびに外し直しが要る。無効なコライダーとは外せない（Unity がエラーにする）ので飛ばし、
        /// 相手が有効にしたときに相手の側で外す。
        /// </summary>
        private void _ApplyIgnores()
        {
            if (!Utilities.IsValid(registry) || registry.vehicles == null)
            {
                return;
            }

            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync other = registry.vehicles[index];
                if (!Utilities.IsValid(other) || other == this || !other.isOwnerMode || other.physicsColliders == null)
                {
                    continue;
                }

                for (int mine = 0; mine < physicsColliders.Length; mine++)
                {
                    Collider own = physicsColliders[mine];
                    if (!Utilities.IsValid(own))
                    {
                        continue;
                    }

                    for (int theirs = 0; theirs < other.physicsColliders.Length; theirs++)
                    {
                        Collider their = other.physicsColliders[theirs];
                        if (Utilities.IsValid(their))
                        {
                            Physics.IgnoreCollision(own, their, true);
                        }
                    }
                }
            }
        }

        private bool _IsLocalOwner()
        {
            VRCPlayerApi local = Networking.LocalPlayer;
            if (!Utilities.IsValid(local))
            {
                // ClientSim を始めない走行のテスト（Udon VM だけ）。プレイヤーがいないので、自分が計算する。
                return true;
            }

            return Networking.IsOwner(local, gameObject);
        }

        private void _RefreshOwner()
        {
            if (!Utilities.IsValid(Networking.LocalPlayer))
            {
                ownerId = NoPlayer;
                return;
            }

            VRCPlayerApi owner = Networking.GetOwner(gameObject);
            ownerId = Utilities.IsValid(owner) ? owner.playerId : NoPlayer;
        }

        private int _LocalPlayerId()
        {
            VRCPlayerApi local = Networking.LocalPlayer;
            return Utilities.IsValid(local) ? local.playerId : NoPlayer;
        }

        public override void OnOwnershipTransferred(VRCPlayerApi player)
        {
            if (!_started)
            {
                _foreignBeforeStart = true;
                return;
            }

            ownerId = Utilities.IsValid(player) ? player.playerId : NoPlayer;
            if (_IsLocalOwner())
            {
                if (!isOwnerMode)
                {
                    _BecomeOwner(true);
                }
            }
            else
            {
                if (isOwnerMode)
                {
                    _BecomeRemote();
                }
                else
                {
                    _ResetHistory();
                }

                _UseHeldSampleFor(ownerId);
                _DropExpiredHolds();
            }

            if (Utilities.IsValid(seat))
            {
                seat._OnOwnerChanged();
            }
        }

        /// <summary>自分の画面で物理を計算する。所有権を受け取ったときは、最新の有効な状態から物理を始め、世代を進めてすぐに送る。</summary>
        private void _BecomeOwner(bool takeOver)
        {
            isOwnerMode = true;
            _ClearCorrection();
            rejectedCount += _holdCount;
            _holdCount = 0;
            _SetPhysicsShape(true);
            if (Utilities.IsValid(body))
            {
                body.isKinematic = false;
                body.interpolation = _ownerInterpolation;
                if (takeOver && _historyCount > 0)
                {
                    int latest = _historyCount - 1;
                    body.transform.SetPositionAndRotation(_historyPositions[latest], _historyRotations[latest]);
                    body.position = _historyPositions[latest];
                    body.rotation = _historyRotations[latest];
                    body.velocity = _historyVelocities[latest];
                    body.angularVelocity = _historyAngulars[latest];
                }
            }

            if (Utilities.IsValid(vehicle))
            {
                vehicle._SetAuthority(true);
            }

            if (takeOver)
            {
                epoch = NextOwnerEpoch(epoch, _lastOwnEpoch);
                if (driverId != NoPlayer && !Utilities.IsValid(VRCPlayerApi.GetPlayerById(driverId)))
                {
                    driverId = NoPlayer;
                }
            }

            _stillTime = 0f;
            _stopSent = false;
            _pendingSend = true;
            _ApplyIgnores();
            _TakeResetBaseline(takeOver);
            _CheckReset();
        }

        private void _BecomeRemote()
        {
            isOwnerMode = false;
            contactCount = 0;
            contactCutoffCount = 0;
            contactPush = Vector3.zero;
            _pendingSend = false;
            _awaitingSerialization = false;

            // 始めた適用は新しいオーナーに任せる（権限を失った領域を書かない）。
            resetApplying = resetApplied;
            if (Utilities.IsValid(vehicle))
            {
                vehicle._SetAuthority(false);
            }

            if (Utilities.IsValid(body))
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = true;
                body.interpolation = RigidbodyInterpolation.None;
            }

            _SetPhysicsShape(false);
            _ResetHistory();
        }

        private void _SetPhysicsShape(bool enabled)
        {
            for (int index = 0; index < physicsColliders.Length; index++)
            {
                Collider shape = physicsColliders[index];
                if (Utilities.IsValid(shape))
                {
                    shape.enabled = enabled;
                }
            }
        }

        private void _ResetHistory()
        {
            _historyCount = 0;
            _snapNext = true;
            _ClearCorrection();
        }

        private void _ClearCorrection()
        {
            _hasCorrection = false;
            _correctionPosition = Vector3.zero;
            _correctionRotation = Quaternion.identity;
            _correctionTime = float.NegativeInfinity;
        }

        /// <summary>座席から呼ぶ。運転手を変えたら、すぐに送る。</summary>
        public void _SetDriver(int playerId)
        {
            driverId = playerId;
            if (isOwnerMode)
            {
                _pendingSend = true;
            }

            _NotifyBoarding();
        }

        /// <summary>同期した運転手がいるか。インスタンスにいない人を指していれば、いないとみなす。</summary>
        public bool _HasDriver()
        {
            return driverId != NoPlayer && Utilities.IsValid(VRCPlayerApi.GetPlayerById(driverId));
        }

        /// <summary>
        /// オーナーになったときの適用済みの番号。受けた状態があればその番号を姿勢と一組で引き継ぐ。受けずにオーナーになった（初代のオーナーと、
        /// Start で Start の前に届いた状態を捨てたオーナーを含む）なら、初期基準の 0 から始め、知っている R は未適用として適用する。
        /// </summary>
        private void _TakeResetBaseline(bool takeOver)
        {
            _baseline = YakimaTankResetController.OwnerBaseline(_baseline, takeOver, _foreignBeforeStart || YakimaTankResetController.HasEarlierPlayer());
            resetApplied = YakimaTankResetController.ResetBaseline(resetApplied);
            resetApplying = resetApplied;
        }

        /// <summary>この領域の状態の基準の由来（<see cref="YakimaTankResetController"/> の Baseline…）。Start の前は未知。</summary>
        public int _GetBaseline()
        {
            return _started ? _baseline : YakimaTankResetController.BaselineUnknown;
        }

        /// <summary>有効な状態の基準を確立しているか（#6 P1-1）。所有者の印や適用済みの番号だけでは決めない。</summary>
        public bool _HasConfirmedState()
        {
            return YakimaTankResetController.IsBaselineConfirmed(_GetBaseline());
        }

        /// <summary>基準が確定していて、指定の R をちょうど適用済みか（#7 の「以上」の照合とは別）。</summary>
        public bool _IsResetAppliedExactly(int exactRequest)
        {
            return YakimaTankResetController.IsRegionSettled(exactRequest, _GetBaseline(), resetApplied, resetApplying);
        }

        /// <summary>受付が、この端末が知った R を知らせる。オーナーでなくても覚えておき、オーナーになったときに適用する。</summary>
        public void _OnResetRequested(int requestValue)
        {
            if (requestValue > resetRequest)
            {
                resetRequest = requestValue;
                if (resetRequest > resetApplied)
                {
                    // R が先に届いたら、前の入力による予測と表示補正を止める（#41 SPEC §2）。
                    _ClearCorrection();
                }
            }

            _CheckReset();
        }

        /// <summary>
        /// 要求を照合し直す（受付の知らせ・Start・所有権の確定・送れなかったときに呼ぶ）。適用の直前にも実際のオーナーかを確かめる。
        /// 初期化の本体は通常の復活と共用する（車両の _Respawn：開始姿勢への移動、速度・角速度・旋回・入力の消去、転輪の解放、_OnVehicleReset で世代を進めてすぐに送る）。
        /// 開始姿勢に置けたときだけ適用済みにする。置けなければ始めた適用を手放し、次の照合で始め直す。
        /// 通常の復活では Life が車体も戻すが、全体リセットでは Life は車体を戻さず、ここで 1 回だけ戻す（SPEC §4 の二重のワープを避ける）。
        /// </summary>
        public void _CheckReset()
        {
            if (!YakimaTankResetController.ShouldStartReset(_started, isOwnerMode && _IsLocalOwner(), resetRequest, resetApplied, resetApplying))
            {
                return;
            }

            resetApplying = resetRequest;
            resetStarts++;
            if (Utilities.IsValid(vehicle) && vehicle._Respawn())
            {
                _CompleteReset();
            }
            else
            {
                resetApplying = resetApplied;
            }
        }

        /// <summary>
        /// 初期化を終えたときに呼ぶ（_CheckReset が車体を開始姿勢に置いた直後）。始めた R を適用済みにして、姿勢・新しい世代と同じ送信で送る。
        /// 所有権を失っていたら書かない。
        /// </summary>
        public void _CompleteReset()
        {
            int completed = YakimaTankResetController.CompletedResetApplied(isOwnerMode, _IsLocalOwner(), resetApplying, resetApplied);
            if (completed == resetApplied)
            {
                return;
            }

            resetApplied = completed;
            _pendingSend = true;
        }

        /// <summary>車両が最初の位置に戻したときに呼ぶ。車体の世代を進めるのはオーナーのここ（初期化）と所有権の取得だけで、ほかの端末は受けた世代を写す。オーナーなら世代を進めてすぐに送る。</summary>
        public void _OnVehicleReset()
        {
            if (!isOwnerMode)
            {
                return;
            }

            epoch++;
            _stillTime = 0f;
            _stopSent = false;
            _pendingSend = true;
        }

        public override void OnPlayerLeft(VRCPlayerApi player)
        {
            if (Utilities.IsValid(player) && player.playerId == driverId)
            {
                _SetDriver(NoPlayer);
            }
        }

        private void _NotifyBoarding()
        {
            if (Utilities.IsValid(seat))
            {
                seat._UpdateBoarding();
            }
        }

        private void Update()
        {
            if (!_started)
            {
                return;
            }

            if (isOwnerMode)
            {
                _UpdateOwner();
            }
            else
            {
                _UpdateRemote();
            }
        }

        private void _UpdateOwner()
        {
            if (!Utilities.IsValid(body) || !Utilities.IsValid(vehicle))
            {
                return;
            }

            bool moving = _IsMovingNow();
            _stillTime = moving ? 0f : _stillTime + Time.deltaTime;
            bool drifted = _stopSent && _hasSent && !_awaitingSerialization && HasDrifted(_sentPosition, _sentRotation, body.position, body.rotation);
            float now = Time.realtimeSinceStartup;
            float sinceRequest = now - _lastRequestTime;
            bool clogged = Networking.IsClogged;
            if (clogged && DecideSend(moving, _stillTime, _stopSent, sinceRequest, sendInterval, drifted, false, _pendingSend) != SendNone)
            {
                _pendingSend = true;
            }

            int action = DecideSend(moving, _stillTime, _stopSent, sinceRequest, sendInterval, drifted, clogged, _pendingSend);

            // 所有権を失った通知が届く前は、オーナーの印だけが残っている。
            if (action == SendNone || !_IsLocalOwner())
            {
                return;
            }

            _stopSent = action == SendStop;
            _pendingSend = false;
            _awaitingSerialization = true;
            _lastRequestTime = now;
            requestedCount++;
            RequestSerialization();
        }

        private bool _IsMovingNow()
        {
            bool hasInput = Utilities.IsValid(vehicle)
                            && (Mathf.Abs(vehicle.throttleInput) > InputDeadZone || Mathf.Abs(vehicle.steerInput) > InputDeadZone);
            return IsMoving(body.velocity.magnitude, body.angularVelocity.magnitude * Mathf.Rad2Deg, hasInput);
        }

        public override void OnPreSerialization()
        {
            // 送る要求をした後に所有権が移っていることがあるので、送る直前にも実際のオーナーかを見る。
            if (!isOwnerMode || !_IsLocalOwner() || !Utilities.IsValid(body))
            {
                return;
            }

            _CaptureSendSample();
        }

        /// <summary>
        /// 送信（3A-5・3C-2）：送る直前に、今の物理の状態を形式3の標本として同期変数へ写す。
        /// 適用済みの番号と、有人車両の採用入力・表示用回転数も同じ標本に載せる。無人・破壊中・直接注入（Bot）は拡張値を 0 にする。
        /// 停止の印は要求したときに決めるが、送るまでに動き出していれば外す。受け手は停止の印の標本を止まったまま置き続けるため。
        /// 初期化と所有権の取得は _stopSent を戻すので、前の世代で決めた停止の印は新しい世代に付かない。
        /// </summary>
        private void _CaptureSendSample()
        {
            if (_stopSent && _IsMovingNow())
            {
                _stopSent = false;
            }

            syncFormat = SyncFormat;
            syncEpoch = epoch;
            _lastOwnEpoch = epoch;
            syncPosition = body.position;
            syncRotation = body.rotation;
            syncVelocity = body.velocity;
            syncAngularVelocity = body.angularVelocity;
            syncStopped = _stopSent;
            syncDriver = driverId;
            syncSender = _LocalPlayerId();
            syncResetApplied = resetApplied;
            _RefreshOwnerExtension(_stopSent);
            syncThrottle = _ownerThrottle;
            syncSteer = _ownerSteer;
            syncBrake = _ownerBrake;
            syncEngineRpm = _ownerEngineRpm;
        }

        /// <summary>
        /// 所有側の今の拡張値を求める。有人で稼働中なら true。
        /// 送るのは座っている本人の手動の採用入力だけで、直接注入（Bot の接続点）・無人・破壊中は 0（D9-A）。
        /// 停止の印、全体リセットの入力保持、知っている R をまだ適用していない間、初期化直後で手動の採用入力がまだ確定していない間は中立＋アイドルにする。
        /// </summary>
        private bool _RefreshOwnerExtension(bool stopped)
        {
            _ownerThrottle = 0f;
            _ownerSteer = 0f;
            _ownerBrake = 0f;
            _ownerEngineRpm = 0f;
            if (!Utilities.IsValid(vehicle) || !Utilities.IsValid(body) || !_HasDriver() || driverId != _LocalPlayerId())
            {
                return false;
            }

            if (Utilities.IsValid(vehicle.life) && vehicle.life._IsDestroyed())
            {
                return false;
            }

            bool manual = vehicle.isReady && vehicle.hasAuthority && vehicle.localDriverSeated
                          && vehicle.adoptedInputSource == YakimaTankVehicle.InputSourceManual
                          && resetApplied >= resetRequest
                          && !(Utilities.IsValid(seat) && seat.inputHeld);
            if (stopped || !manual)
            {
                _ownerEngineRpm = IdleEngineRpm;
                return true;
            }

            _ownerThrottle = Mathf.Clamp(vehicle.throttleInput, -1f, 1f);
            _ownerSteer = Mathf.Clamp(vehicle.steerInput, -1f, 1f);
            _ownerBrake = Mathf.Clamp01(vehicle.brakeInput);
            Transform bodyTransform = body.transform;
            float forwardSpeed = Vector3.Dot(body.velocity, bodyTransform.forward);
            float yawRate = Vector3.Dot(body.angularVelocity, bodyTransform.up);
            float leftSpeed = forwardSpeed + yawRate * halfTrackWidth;
            float rightSpeed = forwardSpeed - yawRate * halfTrackWidth;
            _ownerEngineRpm = PresentationEngineRpm(_ownerThrottle, _ownerBrake, leftSpeed, rightSpeed, engineFullLoadSpeed);
            return true;
        }

        /// <summary>
        /// 表示・音が読む回転数があるか（3A-2 の読み取り境界を形式3へ広げたもの）。
        /// 所有側は今の値、観戦側は最新の有効な標本の値。拡張値が壊れた標本、無人、期限切れでは false で、音は速度由来へ戻す。
        /// </summary>
        public bool _HasPresentationEngineRpm()
        {
            if (isOwnerMode)
            {
                return _RefreshOwnerExtension(false);
            }

            if (_historyCount == 0)
            {
                return false;
            }

            int latest = _historyCount - 1;
            float age = Time.realtimeSinceStartup - _historyTimes[latest];
            return _HasDriver() && resetApplied >= resetRequest
                   && EngineRpmUsable(_historyExtensionValid[latest], _historyStops[latest], age, sendInterval, maxExtrapolation)
                   && _historyEngineRpms[latest] >= IdleEngineRpm;
        }

        /// <summary>表示・音が読む回転数（rpm）。<see cref="_HasPresentationEngineRpm"/> が false なら 0。</summary>
        public float _GetPresentationEngineRpm()
        {
            if (isOwnerMode)
            {
                return _RefreshOwnerExtension(false) ? _ownerEngineRpm : 0f;
            }

            return _HasPresentationEngineRpm() ? _historyEngineRpms[_historyCount - 1] : 0f;
        }

        /// <summary>送れなかった状態は、次に送り直す（停止の印の状態と、姿勢と組の適用済みの番号を落とさないため）。そのときに要求も照合し直す。</summary>
        public override void OnPostSerialization(SerializationResult result)
        {
            _awaitingSerialization = false;
            if (!result.success)
            {
                _pendingSend = true;
                _CheckReset();
                return;
            }

            sentCount++;
            lastSentBytes = result.byteCount;
            _hasSent = true;
            _sentPosition = syncPosition;
            _sentRotation = syncRotation;
        }

        public override void OnDeserialization(DeserializationResult result)
        {
            incomingSendTime = result.sendTime;
            _AcceptState();
        }

        /// <summary>
        /// 受けた状態（同期変数と incomingSendTime）を確かめて履歴に入れる。オーナーでは何もしない。
        /// OnDeserialization から呼ぶ。ClientSim は別のクライアントからの受信を再現できないので、PlayMode のテストはここへ直接入れる。
        /// Start の前に届いた状態は、車体に触らずに覚えておき、Start の終わりにここを通して 1 回だけ使う（仕様書 0.6.2 の 1.3）。
        /// </summary>
        public void _AcceptState()
        {
            if (!_started)
            {
                _foreignBeforeStart = true;
                _KeepEarlyState();
                return;
            }

            if (_IsLocalOwner())
            {
                return;
            }

            if (isOwnerMode)
            {
                _BecomeRemote();
            }

            if (_earlyReceived)
            {
                _UseEarlyState();
                return;
            }

            _RefreshOwner();
            _DropExpiredHolds();
            int kind = ClassifyState(syncFormat, syncPosition, syncRotation, syncVelocity, syncAngularVelocity,
                incomingSendTime, _lastUsedTime, syncSender, ownerId, syncResetApplied, resetApplied, syncEpoch, _acceptedSender, _historyEpoch);
            if (kind == StateReject)
            {
                rejectedCount++;
                return;
            }

            Quaternion rotation = syncRotation.normalized;
            bool extensionValid = ExtensionValid(syncDriver, syncStopped, syncThrottle, syncSteer, syncBrake, syncEngineRpm);
            float throttle = extensionValid ? syncThrottle : 0f;
            float steer = extensionValid ? syncSteer : 0f;
            float brake = extensionValid ? syncBrake : 0f;
            float engineRpm = extensionValid ? syncEngineRpm : 0f;
            if (kind == StateHold)
            {
                _StoreHeldSample(syncSender, incomingSendTime, Time.realtimeSinceStartup, syncEpoch, syncPosition, rotation, syncVelocity, syncAngularVelocity, syncStopped, syncDriver,
                    syncResetApplied, throttle, steer, brake, engineRpm, extensionValid);
                return;
            }

            _UseState(syncSender, syncEpoch,incomingSendTime, syncPosition, rotation, syncVelocity, syncAngularVelocity, syncStopped, syncDriver, syncResetApplied,
                throttle, steer, brake, engineRpm, extensionValid);
        }

        /// <summary>
        /// Start の前に届いた状態を、位置・物理・履歴に触らずに覚える。確かめ方は通常の受信と同じ（ClassifyState）。
        /// 受けた時点のオーナーの状態は候補に、オーナーが分からない・ほかの人の状態は保留に置く。
        /// </summary>
        private void _KeepEarlyState()
        {
            // _IsLocalOwner はローカルのプレイヤーがいないと自分をオーナーとみなす。Start の前はまだ決められないので、ここでは捨てない。
            VRCPlayerApi local = Networking.LocalPlayer;
            if (Utilities.IsValid(local) && Networking.IsOwner(local, gameObject))
            {
                return;
            }

            _RefreshOwner();
            if (_hasEarlyState && _earlySender != ownerId)
            {
                _hasEarlyState = false;
                _StoreEarlySampleAsHeld();
            }

            _DropExpiredHolds();
            float lastUsed = _hasEarlyState ? _earlyTime : _lastUsedTime;
            int accepted = _hasEarlyState ? _earlyResetApplied : resetApplied;
            int acceptedSender = _hasEarlyState ? _earlySender : _acceptedSender;
            int acceptedEpoch = _hasEarlyState ? _earlyEpoch : _historyEpoch;
            int kind = ClassifyState(syncFormat, syncPosition, syncRotation, syncVelocity, syncAngularVelocity,
                incomingSendTime, lastUsed, syncSender, ownerId, syncResetApplied, accepted, syncEpoch, acceptedSender, acceptedEpoch);
            if (kind == StateReject)
            {
                rejectedCount++;
                return;
            }

            _earlyReceived = true;
            Quaternion rotation = syncRotation.normalized;
            bool extensionValid = ExtensionValid(syncDriver, syncStopped, syncThrottle, syncSteer, syncBrake, syncEngineRpm);
            float throttle = extensionValid ? syncThrottle : 0f;
            float steer = extensionValid ? syncSteer : 0f;
            float brake = extensionValid ? syncBrake : 0f;
            float engineRpm = extensionValid ? syncEngineRpm : 0f;
            float now = Time.realtimeSinceStartup;
            if (kind == StateHold)
            {
                _StoreHeldSample(syncSender, incomingSendTime, now, syncEpoch, syncPosition, rotation, syncVelocity, syncAngularVelocity, syncStopped, syncDriver, syncResetApplied,
                    throttle, steer, brake, engineRpm, extensionValid);
                return;
            }

            _hasEarlyState = true;
            _earlySender = syncSender;
            _earlyReceivedTime = now;
            _earlyTime = incomingSendTime;
            _earlyEpoch = syncEpoch;
            _earlyPosition = syncPosition;
            _earlyRotation = rotation;
            _earlyVelocity = syncVelocity;
            _earlyAngular = syncAngularVelocity;
            _earlyStopped = syncStopped;
            _earlyDriver = syncDriver;
            _earlyResetApplied = syncResetApplied;
            _earlyThrottle = throttle;
            _earlySteer = steer;
            _earlyBrake = brake;
            _earlyEngineRpm = engineRpm;
            _earlyExtensionValid = extensionValid;
        }

        /// <summary>
        /// Start の終わり（履歴を捨てた後）に、Start の前に届いた状態を使う。今のオーナーの候補を通常と同じ経路で履歴に入れ、
        /// そのオーナーの保留のほうが新しく、まだ使えるなら、それに置き換える（どちらでも履歴は 1 件）。ほかの人の保留は、所有権が移ったときのために残す。
        /// 停止の印の状態は 1 回しか届かないので、今のオーナーの候補には保留の期限を当てない。
        /// </summary>
        private void _UseEarlyState()
        {
            _earlyReceived = false;
            _RefreshOwner();
            if (_hasEarlyState)
            {
                _hasEarlyState = false;
                if (_earlySender == ownerId)
                {
                    _UseState(_earlySender, _earlyEpoch,_earlyTime, _earlyPosition, _earlyRotation, _earlyVelocity, _earlyAngular, _earlyStopped, _earlyDriver, _earlyResetApplied,
                        _earlyThrottle, _earlySteer, _earlyBrake, _earlyEngineRpm, _earlyExtensionValid);
                }
                else
                {
                    _StoreEarlySampleAsHeld();
                }
            }

            _UseHeldSampleFor(ownerId);
            _DropExpiredHolds();
        }

        /// <summary>オーナーが代わって候補でなくなった状態を、保留へ移す。保留の期限は、移した時刻でなく受けた時刻から数える。</summary>
        private void _StoreEarlySampleAsHeld()
        {
            _StoreHeldSample(_earlySender, _earlyTime, _earlyReceivedTime, _earlyEpoch, _earlyPosition, _earlyRotation, _earlyVelocity, _earlyAngular, _earlyStopped, _earlyDriver,
                _earlyResetApplied, _earlyThrottle, _earlySteer, _earlyBrake, _earlyEngineRpm, _earlyExtensionValid);
        }

        /// <summary>
        /// 検査済みの標本を受け付ける（通常受信・Start 前の候補・保留のどれもここを通る）。適用済みの番号と運転手を標本から写し、
        /// 標本そのものは履歴へ渡す。世代が変われば履歴は捨てられ、次の表示は補間せずに置く。
        /// </summary>
        private void _UseState(int sender, int stateEpoch,float sendTime, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, bool stopped, int driver,
            int applied, float throttle, float steer, float brake, float engineRpm, bool extensionValid)
        {
            // 表示補正（#41 SPEC §1.5）：同じ世代・同じ適用済み番号の続きだけ、直前の表示と新しい基準の差を短く残す。
            // 世代・番号が変わる標本、最初の標本では補正を捨てて基準へ置く。接触と履歴には補正を使わない。
            bool canCorrect = _historyCount > 0 && !_snapNext && stateEpoch == _historyEpoch && applied == resetApplied
                              && resetApplied >= resetRequest && !_LifeBlocksPrediction();
            float display = DisplayTime(Networking.SimulationTime(gameObject), Time.realtimeSinceStartup, sendInterval);
            Vector3 oldPosition = Vector3.zero;
            Quaternion oldRotation = Quaternion.identity;
            if (canCorrect)
            {
                oldPosition = _InterpolatedPosition(display, driverId);
                oldRotation = _InterpolatedRotation(display, driverId);
                if (_hasCorrection)
                {
                    float factor = CorrectionFactor(Time.realtimeSinceStartup - _correctionTime);
                    oldPosition += _correctionPosition * factor;
                    oldRotation = Quaternion.Slerp(Quaternion.identity, _correctionRotation, factor) * oldRotation;
                }
            }

            _baseline = YakimaTankResetController.BaselineReceived;
            _acceptedSender = sender;
            resetApplied = applied;
            resetApplying = applied;
            _AddSampleToHistory(stateEpoch, sendTime, position, rotation, velocity, angularVelocity, stopped, throttle, steer, brake, engineRpm, extensionValid);
            driverId = Utilities.IsValid(VRCPlayerApi.GetPlayerById(driver)) ? driver : NoPlayer;
            if (canCorrect)
            {
                Vector3 newPosition = _InterpolatedPosition(display, driverId);
                Quaternion newRotation = _InterpolatedRotation(display, driverId);
                _correctionPosition = CorrectionPosition(oldPosition - newPosition);
                _correctionRotation = CorrectionRotation(oldRotation * Quaternion.Inverse(newRotation));
                _correctionTime = Time.realtimeSinceStartup;
                _hasCorrection = _correctionPosition.sqrMagnitude > 0f
                                 || Quaternion.Angle(_correctionRotation, Quaternion.identity) > 0f;
            }
            else
            {
                _ClearCorrection();
            }

            _NotifyBoarding();
        }

        /// <summary>履歴（3A-5）：検査済みの標本だけを入れる。補間・接触の予測値はここへ戻さない。</summary>
        private void _AddSampleToHistory(int stateEpoch, float sendTime, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity,
            bool stopped, float throttle, float steer, float brake, float engineRpm, bool extensionValid)
        {
            int kept = KeepHistory(stateEpoch, _historyEpoch, _historyCount);
            if (kept != _historyCount)
            {
                _snapNext = true;
            }

            _historyEpoch = stateEpoch;
            epoch = stateEpoch;
            _historyCount = PushHistory(_historyTimes, _historyPositions, _historyRotations, _historyVelocities, _historyAngulars, _historyStops,
                _historyThrottles, _historySteers, _historyBrakes, _historyEngineRpms, _historyExtensionValid,
                kept, sendTime, position, rotation, velocity, angularVelocity, stopped, throttle, steer, brake, engineRpm, extensionValid);
            _lastUsedTime = sendTime;

            // 使ったときに 1 回だけ決める。読むたびに決めると、上限の位置で止まっている表示が標本の位置へ跳んで戻る。
            _latestFresh = PredictionFresh(DisplayTime(Networking.SimulationTime(gameObject), Time.realtimeSinceStartup, sendInterval), sendTime, maxExtrapolation);
        }

        private void _StoreHeldSample(int sender, float sendTime, float received, int stateEpoch, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, bool stopped,
            int driver, int applied, float throttle, float steer, float brake, float engineRpm, bool extensionValid)
        {
            int index = StoreHold(_holdSenders, _holdReceived, _holdTimes, _holdCount, sender, sendTime, received);
            bool regressed = index >= 0 && index < _holdCount && _holdSenders[index] == sender
                             && (!EpochUsable(sender, stateEpoch, sender, _holdEpochs[index]) || applied < _holdResetApplied[index]);
            if (index < 0 || regressed)
            {
                rejectedCount++;
                return;
            }

            if (index < _holdCount && _holdSenders[index] != sender)
            {
                // あふれて、別の人の保留を捨てた。
                rejectedCount++;
            }

            _holdSenders[index] = sender;
            _holdReceived[index] = received;
            _holdTimes[index] = sendTime;
            _holdEpochs[index] = stateEpoch;
            _holdPositions[index] = position;
            _holdRotations[index] = rotation;
            _holdVelocities[index] = velocity;
            _holdAngulars[index] = angularVelocity;
            _holdStops[index] = stopped;
            _holdDrivers[index] = driver;
            _holdResetApplied[index] = applied;
            _holdThrottles[index] = throttle;
            _holdSteers[index] = steer;
            _holdBrakes[index] = brake;
            _holdEngineRpms[index] = engineRpm;
            _holdExtensionValid[index] = extensionValid;
            _holdCount = Mathf.Max(_holdCount, index + 1);
        }

        /// <summary>
        /// 所有権が移った相手の保留があれば、使えるときは履歴を捨ててすぐに置き、使っても使わなくても消す。ほかの人の保留は残す。
        /// 保留した後に、より新しい適用済みの番号か、同じ人のより新しい世代を受けていれば使わない（所有者の変更だけを根拠に古い結果へ戻さない）。
        /// </summary>
        private void _UseHeldSampleFor(int owner)
        {
            int index = FindHold(_holdSenders, _holdCount, owner);
            if (index < 0)
            {
                return;
            }

            if (HoldUsable(_holdTimes[index], _holdReceived[index], Time.realtimeSinceStartup, _lastUsedTime, _holdResetApplied[index], resetApplied)
                && EpochUsable(owner, _holdEpochs[index], _acceptedSender, _historyEpoch))
            {
                _ResetHistory();
                _UseState(owner, _holdEpochs[index],_holdTimes[index], _holdPositions[index], _holdRotations[index],
                    _holdVelocities[index], _holdAngulars[index], _holdStops[index], _holdDrivers[index], _holdResetApplied[index],
                    _holdThrottles[index], _holdSteers[index], _holdBrakes[index], _holdEngineRpms[index], _holdExtensionValid[index]);
            }
            else
            {
                rejectedCount++;
            }

            _RemoveHold(index);
        }

        private void _DropExpiredHolds()
        {
            float now = Time.realtimeSinceStartup;
            for (int index = _holdCount - 1; index >= 0; index--)
            {
                if (now - _holdReceived[index] > HoldLifetime)
                {
                    rejectedCount++;
                    _RemoveHold(index);
                }
            }
        }

        /// <summary>最後の保留を空いた所へ移して詰める（保留の順番は意味を持たない。古さは受けた時刻で見る）。</summary>
        private void _RemoveHold(int index)
        {
            int last = _holdCount - 1;
            if (index != last)
            {
                _holdSenders[index] = _holdSenders[last];
                _holdReceived[index] = _holdReceived[last];
                _holdTimes[index] = _holdTimes[last];
                _holdEpochs[index] = _holdEpochs[last];
                _holdPositions[index] = _holdPositions[last];
                _holdRotations[index] = _holdRotations[last];
                _holdVelocities[index] = _holdVelocities[last];
                _holdAngulars[index] = _holdAngulars[last];
                _holdStops[index] = _holdStops[last];
                _holdDrivers[index] = _holdDrivers[last];
                _holdResetApplied[index] = _holdResetApplied[last];
                _holdThrottles[index] = _holdThrottles[last];
                _holdSteers[index] = _holdSteers[last];
                _holdBrakes[index] = _holdBrakes[last];
                _holdEngineRpms[index] = _holdEngineRpms[last];
                _holdExtensionValid[index] = _holdExtensionValid[last];
            }

            _holdCount = last;
        }

        private void _UpdateRemote()
        {
            if (_historyCount == 0 || !Utilities.IsValid(body))
            {
                return;
            }

            int latest = _historyCount - 1;
            Vector3 position;
            Quaternion rotation;
            if (_snapNext)
            {
                position = _historyPositions[latest];
                rotation = _historyRotations[latest];
                _snapNext = false;
                _ClearCorrection();
            }
            else
            {
                float display = DisplayTime(Networking.SimulationTime(gameObject), Time.realtimeSinceStartup, sendInterval);
                position = _InterpolatedPosition(display, driverId);
                rotation = _InterpolatedRotation(display, driverId);
                if (_hasCorrection)
                {
                    if (resetApplied < resetRequest || _LifeBlocksPrediction())
                    {
                        _ClearCorrection();
                    }
                    else
                    {
                        float factor = CorrectionFactor(Time.realtimeSinceStartup - _correctionTime);
                        if (factor < 0.001f)
                        {
                            _ClearCorrection();
                        }
                        else
                        {
                            position += _correctionPosition * factor;
                            rotation = Quaternion.Slerp(Quaternion.identity, _correctionRotation, factor) * rotation;
                        }
                    }
                }
            }

            body.transform.SetPositionAndRotation(position, rotation);
        }

        /// <summary>
        /// 補間（3A-5）と入力予測（3C-3）：履歴を表示する時刻で読む。接触用の今の時刻の読みとは分ける。
        /// 表示時刻が最新の標本より後で、有人・有効な拡張値・リセットと生存が確定しているときだけ、外挿区間を入力で進める。
        /// 補間区間、無人、拡張値が壊れた標本、使ったときに外挿の区間を過ぎていた標本では従来の補間・等速外挿のまま。
        /// </summary>
        private Vector3 _InterpolatedPosition(float displayTime, int driver)
        {
            int latest = _historyCount - 1;
            if (latest < 0 || displayTime <= _historyTimes[latest] || !_CanPredictLatest(driver))
            {
                return SamplePosition(_historyTimes, _historyPositions, _historyVelocities, _historyStops, _historyCount, displayTime, maxExtrapolation);
            }

            return PredictPosition(_historyPositions[latest], _historyRotations[latest], _historyVelocities[latest], _historyAngulars[latest],
                _historyThrottles[latest], _historySteers[latest], _historyBrakes[latest],
                displayTime - _historyTimes[latest], maxExtrapolation,
                vehicle.mass, vehicle.driveTorque, vehicle.brakeTorque, vehicle.idleBrakeTorque,
                vehicle.maxForwardSpeed, vehicle.maxReverseSpeed, vehicle.wheelRadius,
                vehicle.maxTurnRate, vehicle.turnAcceleration);
        }

        private Quaternion _InterpolatedRotation(float displayTime, int driver)
        {
            int latest = _historyCount - 1;
            if (latest < 0 || displayTime <= _historyTimes[latest] || !_CanPredictLatest(driver))
            {
                return SampleRotation(_historyTimes, _historyRotations, _historyAngulars, _historyStops, _historyCount, displayTime, maxExtrapolation);
            }

            return PredictRotation(_historyRotations[latest], _historyAngulars[latest], _historySteers[latest],
                displayTime - _historyTimes[latest], maxExtrapolation, vehicle.maxTurnRate, vehicle.turnAcceleration);
        }

        private bool _LifeBlocksPrediction()
        {
            return Utilities.IsValid(vehicle) && Utilities.IsValid(vehicle.life)
                   && (vehicle.life.presentationRequests == 0 || vehicle.life._IsDestroyed());
        }

        /// <summary>
        /// 最新の標本から入力予測を進めてよいか。適用済みの番号は「以上」でなく R と一致で見る。R より先に届いた番号も、
        /// Life だけが先に進んだ間も、リセットが終わったとこの端末では言えないため。受け付けと表示補正の照合（#7）は「以上」のまま。
        /// </summary>
        private bool _CanPredictLatest(int driver)
        {
            if (_historyCount == 0 || !Utilities.IsValid(vehicle))
            {
                return false;
            }

            int latest = _historyCount - 1;
            return _latestFresh && !_historyStops[latest] && _historyExtensionValid[latest]
                   && driver != NoPlayer && Utilities.IsValid(VRCPlayerApi.GetPlayerById(driver))
                   && resetApplied == resetRequest && !_LifeBlocksPrediction()
                   && (!Utilities.IsValid(vehicle.life) || vehicle.life.resetApplied == resetRequest);
        }

        /// <summary>
        /// 表示用の速度（ワールドの向き、m/s。仕様書 0.7.0 の 1.1）。履帯・転輪・エンジンの音などの演出が、各クライアントで読む。
        /// オーナーは Rigidbody の値、オーナー以外は最新の受けた状態の値（<see cref="DisplayVelocity"/>）。
        /// </summary>
        public Vector3 _GetDisplayVelocity()
        {
            return _DisplayValue(false);
        }

        /// <summary>表示用の角速度（ワールドの向き、rad/s）。決め方は <see cref="_GetDisplayVelocity"/> と同じ。</summary>
        public Vector3 _GetDisplayAngularVelocity()
        {
            return _DisplayValue(true);
        }

        private Vector3 _DisplayValue(bool angular)
        {
            if (isOwnerMode)
            {
                if (!Utilities.IsValid(body))
                {
                    return Vector3.zero;
                }

                return angular ? body.angularVelocity : body.velocity;
            }

            // 履歴の配列は先に確保してあるので、状態がなくても 0 番は読める（値は使わない）。
            int latest = Mathf.Max(0, _historyCount - 1);
            float display = DisplayTime(Networking.SimulationTime(gameObject), Time.realtimeSinceStartup, sendInterval);
            Vector3 latestValue = angular ? _historyAngulars[latest] : _historyVelocities[latest];
            Vector3 conventional = DisplayVelocity(_historyCount > 0, latestValue, _historyStops[latest], display,
                _historyTimes[latest], maxExtrapolation);
            // 最新標本の速度が 0 でも、有人入力があれば発進・旋回開始として予測する。止めるのは停止印と上限超過だけ。
            if (_historyCount == 0 || display <= _historyTimes[latest] || _historyStops[latest]
                || display - _historyTimes[latest] > Mathf.Max(0f, maxExtrapolation) || !_CanPredictLatest(driverId))
            {
                return conventional;
            }

            float elapsed = display - _historyTimes[latest];
            return angular
                ? PredictAngularVelocity(_historyRotations[latest], _historyAngulars[latest], _historySteers[latest], elapsed, maxExtrapolation,
                    vehicle.maxTurnRate, vehicle.turnAcceleration)
                : PredictVelocity(_historyRotations[latest], _historyVelocities[latest], _historyAngulars[latest],
                    _historyThrottles[latest], _historySteers[latest], _historyBrakes[latest], elapsed, maxExtrapolation,
                    vehicle.mass, vehicle.driveTorque, vehicle.brakeTorque, vehicle.idleBrakeTorque,
                    vehicle.maxForwardSpeed, vehicle.maxReverseSpeed, vehicle.wheelRadius,
                    vehicle.maxTurnRate, vehicle.turnAcceleration);
        }

        /// <summary>デバッグ UI：オーナー以外で、最新の状態の古さ（秒）。状態がなければ負。</summary>
        public float _GetAge()
        {
            return _historyCount == 0 ? -1f : Time.realtimeSinceStartup - _historyTimes[_historyCount - 1];
        }

        /// <summary>
        /// 接触用の姿勢（仕様書 0.4.0 の 1.2）を、車体の箱の位置と向き・速度にして contactBox… に書く。相手の同期の Udon が呼ぶ。
        /// オーナーなら Rigidbody の今の値、オーナー以外なら最新の有効な状態を今の時刻まで進めた値。表示の Transform は動かさない。
        /// </summary>
        public int _UpdateContactPose(float now)
        {
            if (!_started || !_hasBox)
            {
                return ContactNone;
            }

            Vector3 position;
            Quaternion rotation;
            if (isOwnerMode)
            {
                position = body.position;
                rotation = body.rotation;
                contactVelocity = body.velocity;
            }
            else
            {
                if (_historyCount == 0)
                {
                    return ContactNone;
                }

                int latest = _historyCount - 1;
                bool stopped = _historyStops[latest];
                float age = now - _historyTimes[latest];
                int status = ContactStatus(true, stopped, age);
                if (status != ContactUse)
                {
                    return status;
                }

                position = _ContactSamplePosition(latest, stopped, age);
                rotation = _ContactSampleRotation(latest, stopped, age);
                contactVelocity = ContactVelocity(_historyVelocities[latest], stopped);
            }

            contactBoxCenter = position + rotation * _boxLocalCenter;
            contactBoxRotation = rotation * _boxLocalRotation;
            return ContactUse;
        }

        /// <summary>接触（3A-5）：最新の標本を今の時刻まで進めて読む。表示の補間（表示する時刻）とは別の時刻・別の計算で、結果は履歴へ戻さない。</summary>
        private Vector3 _ContactSamplePosition(int latest, bool stopped, float age)
        {
            return ContactPosition(_historyPositions[latest], _historyVelocities[latest], stopped, age, maxExtrapolation);
        }

        private Quaternion _ContactSampleRotation(int latest, bool stopped, float age)
        {
            return ContactRotation(_historyRotations[latest], _historyAngulars[latest], stopped, age, maxExtrapolation);
        }

        /// <summary>
        /// 車両同士の簡易衝突（仕様書 0.4.0）。オーナーの車両が物理の更新の最初に呼び、自車の速度に足す変化を返す。
        /// 相手の Rigidbody も位置も動かさない。接触のための同期変数やイベントは使わず、相手の最新の有効な状態から毎回求める。
        /// </summary>
        public Vector3 _ContactVelocityChange()
        {
            contactCount = 0;
            contactCutoffCount = 0;
            contactPush = Vector3.zero;
            if (!isOwnerMode || !Utilities.IsValid(registry) || registry.vehicles == null)
            {
                return Vector3.zero;
            }

            float now = Time.realtimeSinceStartup;
            if (_UpdateContactPose(now) != ContactUse)
            {
                return Vector3.zero;
            }

            float deltaTime = Time.fixedDeltaTime;
            Vector3 stop = Vector3.zero;
            Vector3 push = Vector3.zero;
            YakimaTankVehicleSync[] others = registry.vehicles;
            for (int index = 0; index < others.Length; index++)
            {
                YakimaTankVehicleSync other = others[index];
                if (!Utilities.IsValid(other) || other == this)
                {
                    continue;
                }

                int status = other._UpdateContactPose(now);
                if (status == ContactStale)
                {
                    contactCutoffCount++;
                    continue;
                }

                if (status != ContactUse)
                {
                    continue;
                }

                // 箱を囲む球が離れていれば、重なりを求めない（Udon の呼び出しを減らす。結果は変わらない）。
                float reach = contactRadius + other.contactRadius;
                if ((other.contactBoxCenter - contactBoxCenter).sqrMagnitude >= reach * reach)
                {
                    continue;
                }

                Vector3 separation = HorizontalPenetration(contactBoxCenter, contactBoxRotation, contactBoxHalf,
                    other.contactBoxCenter, other.contactBoxRotation, other.contactBoxHalf);
                float depth = separation.magnitude;
                if (depth <= 0f)
                {
                    continue;
                }

                Vector3 normal = separation / depth;
                contactCount++;
                stop += ContactStopChange(contactVelocity, other.contactVelocity, normal, contactStopRate, deltaTime);
                push += ContactPush(normal, depth, contactPushStrength, contactMaxPushAcceleration);
            }

            contactPush = Vector3.ClampMagnitude(push, contactMaxPushAcceleration);
            return ContactTotalChange(stop, push, contactMaxPushAcceleration, deltaTime);
        }

        // ---- 計算（EditMode で確かめる） ----

        /// <summary>
        /// 受けた状態を使う（StateUse）・送った人が今のオーナーでないので保留する（StateHold）・使わない（StateReject）。
        /// 適用済みの番号は形式と一組で見る（<see cref="YakimaTankResetController.IsAppliedValid"/>）。保留する状態にも同じ確かめを掛ける。
        /// 世代は送った人と一組で見る（<see cref="EpochUsable"/>）。
        /// </summary>
        public static int ClassifyState(byte format, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity,
            float sendTime, float lastUsedTime, int sender, int owner, int resetApplied, int acceptedResetApplied,
            int epoch, int acceptedSender, int acceptedEpoch)
        {
            // 比べ方を「範囲の内なら通す」にして、NaN（どの比べ方も false）と無限大を同じ所で弾く。
            bool valid = format == SyncFormat
                         && YakimaTankResetController.IsAppliedValid(resetApplied, acceptedResetApplied)
                         && Mathf.Abs(position.x) <= MaxPosition && Mathf.Abs(position.y) <= MaxPosition && Mathf.Abs(position.z) <= MaxPosition
                         && Mathf.Abs(Mathf.Sqrt(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w) - 1f) <= RotationTolerance
                         && velocity.magnitude <= MaxSpeed
                         && angularVelocity.magnitude <= MaxAngularSpeed
                         && YakimaTankResetController.IsSendTimeValid(sendTime, lastUsedTime)
                         && sender != NoPlayer
                         && EpochUsable(sender, epoch, acceptedSender, acceptedEpoch);
            if (!valid)
            {
                return StateReject;
            }

            return sender == owner ? StateUse : StateHold;
        }

        /// <summary>
        /// 車体の世代を使うか。0 以上で、同じ人が送った世代なら、最後に使った世代より小さくない。
        /// 別の人の小さい世代は弾かない。状態を受けずにオーナーになった人は低い世代から始めることがあり、今のオーナーの状態を正とするため（2026-12-23 の決定）。
        /// </summary>
        public static bool EpochUsable(int sender, int epoch, int acceptedSender, int acceptedEpoch)
        {
            return epoch >= 0 && (sender != acceptedSender || epoch >= acceptedEpoch);
        }

        /// <summary>所有権を取ったときの世代。引き継いだ世代と、自分が前に送った世代の、大きい方の次。</summary>
        public static int NextOwnerEpoch(int epoch, int lastOwnEpoch)
        {
            return Mathf.Max(epoch, lastOwnEpoch) + 1;
        }

        /// <summary>標本から入力予測を始めてよい新しさか。表示する時刻で、外挿の上限をまだ過ぎていない。</summary>
        public static bool PredictionFresh(float displayTime, float sendTime, float maxExtrapolation)
        {
            return displayTime - sendTime <= Mathf.Max(0f, maxExtrapolation);
        }

        /// <summary>
        /// 形式3の拡張値が使えるか（RF-08）。基本状態の検査（<see cref="ClassifyState"/>）とは分け、ここが false でも基本状態と適用済みの番号は受ける。
        /// 無人は4値とも 0、有人で稼働中は回転数 800〜3200、停止の印では中立＋アイドルだけを有効とする。
        /// 範囲の比べ方で NaN と無限大も弾く。前の標本のスロットル・回転数は引き継がない。
        /// </summary>
        public static bool ExtensionValid(int driver, bool stopped, float throttle, float steer, float brake, float engineRpm)
        {
            bool inRange = throttle >= -1f && throttle <= 1f
                           && steer >= -1f && steer <= 1f
                           && brake >= 0f && brake <= 1f
                           && engineRpm >= 0f && engineRpm <= MaxEngineRpm;
            if (!inRange)
            {
                return false;
            }

            if (driver == NoPlayer)
            {
                return throttle == 0f && steer == 0f && brake == 0f && engineRpm == 0f;
            }

            if (engineRpm < IdleEngineRpm)
            {
                return false;
            }

            return !stopped || throttle == 0f && steer == 0f && brake == 0f && engineRpm == IdleEngineRpm;
        }

        /// <summary>
        /// 有人で稼働中の表示用エンジン回転数（#41 SPEC §3.2）。
        /// q = max(|スロットル| × (1 − ブレーキ), 左右の速さから求めた速度由来負荷) を 0〜1 に収め、800 + 2400q とする。
        /// 音源・クリップの有無には依存しない。速度由来負荷の式は演出側の EngineLoadTarget と同じ。
        /// </summary>
        public static float PresentationEngineRpm(float throttle, float brake, float leftSpeed, float rightSpeed, float fullLoadSpeed)
        {
            float safeThrottle = throttle >= -1f && throttle <= 1f ? throttle : 0f;
            float safeBrake = brake >= 0f && brake <= 1f ? brake : 0f;
            float speedLoad = 0f;
            if (fullLoadSpeed > 0f && fullLoadSpeed <= float.MaxValue
                && Mathf.Abs(leftSpeed) <= float.MaxValue && Mathf.Abs(rightSpeed) <= float.MaxValue)
            {
                speedLoad = Mathf.Clamp01((Mathf.Abs(leftSpeed) + Mathf.Abs(rightSpeed)) * 0.5f / fullLoadSpeed);
            }

            float load = Mathf.Clamp01(Mathf.Max(Mathf.Abs(safeThrottle) * (1f - safeBrake), speedLoad));
            return IdleEngineRpm + (MaxEngineRpm - IdleEngineRpm) * load;
        }

        /// <summary>
        /// 観戦側で最新の回転数を音に使えるか。拡張値が壊れた標本では使わず、停止の印でない標本は
        /// 送る間隔＋外挿上限を過ぎたら古い負荷を捨てる（停止の印は1回しか届かないので期限を当てない）。
        /// </summary>
        public static bool EngineRpmUsable(bool extensionValid, bool stopped, float age, float sendInterval, float maxExtrapolation)
        {
            if (!extensionValid)
            {
                return false;
            }

            return stopped || age <= Mathf.Max(0f, sendInterval) + Mathf.Max(0f, maxExtrapolation);
        }

        /// <summary>表示補正の位置の差。上限を超えた分は切り、大きなずれでは補正しない。</summary>
        public static Vector3 CorrectionPosition(Vector3 difference)
        {
            return difference.magnitude > CorrectionLargePosition
                ? Vector3.zero
                : Vector3.ClampMagnitude(difference, CorrectionMaxPosition);
        }

        /// <summary>表示補正の向きの差。上限を超えた分は切り、大きなずれでは補正しない。</summary>
        public static Quaternion CorrectionRotation(Quaternion difference)
        {
            float angle = Quaternion.Angle(difference, Quaternion.identity);
            if (!(angle > 0f) || angle > CorrectionLargeAngle)
            {
                return Quaternion.identity;
            }

            return Quaternion.Slerp(Quaternion.identity, difference, Mathf.Min(1f, CorrectionMaxAngle / angle));
        }

        /// <summary>表示補正が残る割合。時定数 <see cref="CorrectionResponseSeconds"/> で消える。</summary>
        public static float CorrectionFactor(float age)
        {
            return age <= 0f ? 1f : Mathf.Exp(-age / CorrectionResponseSeconds);
        }

        /// <summary>times[i] ≦ time ＜ times[i + 1] の i。最初より前は -1、最新より後は最後の番号。</summary>
        public static int FindSegment(float[] times, int count, float time)
        {
            if (count == 0 || time < times[0])
            {
                return -1;
            }

            for (int index = 0; index < count - 1; index++)
            {
                if (time < times[index + 1])
                {
                    return index;
                }
            }

            return count - 1;
        }

        public static Vector3 Hermite(Vector3 p0, Vector3 v0, float t0, Vector3 p1, Vector3 v1, float t1, float time)
        {
            float span = t1 - t0;
            if (span <= 0f)
            {
                return p1;
            }

            float s = Mathf.Clamp01((time - t0) / span);
            float s2 = s * s;
            float s3 = s2 * s;
            return (2f * s3 - 3f * s2 + 1f) * p0
                   + (s3 - 2f * s2 + s) * span * v0
                   + (-2f * s3 + 3f * s2) * p1
                   + (s3 - s2) * span * v1;
        }

        public static Quaternion SlerpBetween(Quaternion r0, float t0, Quaternion r1, float t1, float time)
        {
            float span = t1 - t0;
            return span <= 0f ? r1 : Quaternion.Slerp(r0, r1, Mathf.Clamp01((time - t0) / span));
        }

        public static Vector3 ExtrapolatePosition(Vector3 position, Vector3 velocity, float elapsed, float maxExtrapolation)
        {
            return position + velocity * Mathf.Clamp(elapsed, 0f, maxExtrapolation);
        }

        public static Quaternion ExtrapolateRotation(Quaternion rotation, Vector3 angularVelocity, float elapsed, float maxExtrapolation)
        {
            float speed = angularVelocity.magnitude;
            if (speed <= 0f)
            {
                return rotation;
            }

            float angle = speed * Mathf.Clamp(elapsed, 0f, maxExtrapolation) * Mathf.Rad2Deg;
            return Quaternion.AngleAxis(angle, angularVelocity / speed) * rotation;
        }

        /// <summary>
        /// 入力予測の位置（#41 段階2）。最新の標本から外挿区間だけ、採用入力で前後速度と旋回を進める。
        /// 横・上下の速度は受けた値を保ち、地面拘束と横滑りは解かない。等速外挿へ入力の加速を二重に足さない。
        /// 値が使えなければ従来の等速外挿へ戻す。表示だけに使い、接触・引き継ぎ・履歴には使わない。
        /// </summary>
        public static Vector3 PredictPosition(Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity,
            float throttle, float steer, float brake, float elapsed, float maxExtrapolation,
            float mass, float driveTorque, float brakeTorque, float idleBrakeTorque,
            float maxForwardSpeed, float maxReverseSpeed, float wheelRadius, float maxTurnRate, float turnAcceleration)
        {
            float span = Mathf.Clamp(elapsed, 0f, Mathf.Max(0f, maxExtrapolation));
            if (span <= 0f || !PredictionValuesUsable(throttle, steer, brake, mass, driveTorque, brakeTorque, idleBrakeTorque,
                    maxForwardSpeed, maxReverseSpeed, wheelRadius))
            {
                return ExtrapolatePosition(position, velocity, elapsed, maxExtrapolation);
            }

            Vector3 forward = rotation * Vector3.forward;
            Vector3 up = rotation * Vector3.up;
            float forwardSpeed = Vector3.Dot(velocity, forward);
            Vector3 lateral = velocity - forward * forwardSpeed;
            float averageSpeed = PredictedForward(forwardSpeed, throttle, steer, brake, span,
                mass, driveTorque, brakeTorque, idleBrakeTorque, maxForwardSpeed, maxReverseSpeed, wheelRadius, true);
            float yawDegrees = PredictedYawRate(Vector3.Dot(angularVelocity, up) * Mathf.Rad2Deg, steer, span,
                maxTurnRate, turnAcceleration, true) * span;
            Vector3 midpointForward = Quaternion.AngleAxis(yawDegrees * 0.5f, up) * forward;
            return position + midpointForward * (averageSpeed * span) + lateral * span;
        }

        /// <summary>入力予測の向き。操舵で旋回の速さを進め、ピッチ・ロールの角速度は受けた値を保つ。</summary>
        public static Quaternion PredictRotation(Quaternion rotation, Vector3 angularVelocity, float steer,
            float elapsed, float maxExtrapolation, float maxTurnRate, float turnAcceleration)
        {
            float span = Mathf.Clamp(elapsed, 0f, Mathf.Max(0f, maxExtrapolation));
            if (span <= 0f || !(steer >= -1f && steer <= 1f))
            {
                return ExtrapolateRotation(rotation, angularVelocity, elapsed, maxExtrapolation);
            }

            Vector3 up = rotation * Vector3.up;
            float yawRate = Vector3.Dot(angularVelocity, up);
            Vector3 perpendicular = angularVelocity - up * yawRate;
            float averageYaw = PredictedYawRate(yawRate * Mathf.Rad2Deg, steer, span, maxTurnRate, turnAcceleration, true);
            Quaternion yaw = Quaternion.AngleAxis(averageYaw * span, up);
            float perpendicularSpeed = perpendicular.magnitude;
            Quaternion tilt = perpendicularSpeed > 0f
                ? Quaternion.AngleAxis(perpendicularSpeed * span * Mathf.Rad2Deg, perpendicular / perpendicularSpeed)
                : Quaternion.identity;
            return yaw * tilt * rotation;
        }

        /// <summary>入力予測の表示用速度。外挿上限を過ぎたら 0（表示も止まっている）。</summary>
        public static Vector3 PredictVelocity(Quaternion rotation, Vector3 velocity, Vector3 angularVelocity,
            float throttle, float steer, float brake, float elapsed, float maxExtrapolation,
            float mass, float driveTorque, float brakeTorque, float idleBrakeTorque,
            float maxForwardSpeed, float maxReverseSpeed, float wheelRadius, float maxTurnRate, float turnAcceleration)
        {
            if (elapsed > maxExtrapolation)
            {
                return Vector3.zero;
            }

            float span = Mathf.Clamp(elapsed, 0f, Mathf.Max(0f, maxExtrapolation));
            if (span <= 0f || !PredictionValuesUsable(throttle, steer, brake, mass, driveTorque, brakeTorque, idleBrakeTorque,
                    maxForwardSpeed, maxReverseSpeed, wheelRadius))
            {
                return velocity;
            }

            Vector3 forward = rotation * Vector3.forward;
            Vector3 up = rotation * Vector3.up;
            float forwardSpeed = Vector3.Dot(velocity, forward);
            Vector3 lateral = velocity - forward * forwardSpeed;
            float finalSpeed = PredictedForward(forwardSpeed, throttle, steer, brake, span,
                mass, driveTorque, brakeTorque, idleBrakeTorque, maxForwardSpeed, maxReverseSpeed, wheelRadius, false);
            float yawDegrees = PredictedYawRate(Vector3.Dot(angularVelocity, up) * Mathf.Rad2Deg, steer, span,
                maxTurnRate, turnAcceleration, true) * span;
            Vector3 finalForward = Quaternion.AngleAxis(yawDegrees, up) * forward;
            return finalForward * finalSpeed + lateral;
        }

        /// <summary>入力予測の表示用角速度。外挿上限を過ぎたら 0。</summary>
        public static Vector3 PredictAngularVelocity(Quaternion rotation, Vector3 angularVelocity, float steer,
            float elapsed, float maxExtrapolation, float maxTurnRate, float turnAcceleration)
        {
            if (elapsed > maxExtrapolation)
            {
                return Vector3.zero;
            }

            float span = Mathf.Clamp(elapsed, 0f, Mathf.Max(0f, maxExtrapolation));
            if (span <= 0f || !(steer >= -1f && steer <= 1f))
            {
                return angularVelocity;
            }

            Vector3 up = rotation * Vector3.up;
            float yawRate = Vector3.Dot(angularVelocity, up);
            Vector3 perpendicular = angularVelocity - up * yawRate;
            float finalYaw = PredictedYawRate(yawRate * Mathf.Rad2Deg, steer, span, maxTurnRate, turnAcceleration, false);
            return perpendicular + up * (finalYaw * Mathf.Deg2Rad);
        }

        private static bool PredictionValuesUsable(float throttle, float steer, float brake,
            float mass, float driveTorque, float brakeTorque, float idleBrakeTorque,
            float maxForwardSpeed, float maxReverseSpeed, float wheelRadius)
        {
            return throttle >= -1f && throttle <= 1f && steer >= -1f && steer <= 1f && brake >= 0f && brake <= 1f
                   && mass > 0f && mass <= float.MaxValue && wheelRadius > 0f && wheelRadius <= float.MaxValue
                   && driveTorque >= 0f && driveTorque <= float.MaxValue
                   && brakeTorque >= 0f && brakeTorque <= float.MaxValue
                   && idleBrakeTorque >= 0f && idleBrakeTorque <= float.MaxValue
                   && maxForwardSpeed >= 0f && maxForwardSpeed <= float.MaxValue
                   && maxReverseSpeed >= 0f && maxReverseSpeed <= float.MaxValue;
        }

        /// <summary>
        /// 前後速度を入力で進める。駆動と制動は車両の既存の式（CalculateDriveTorque ほか）を使い、短い区間を分けて積分する。
        /// 制動だけで逆向きに走り出さない。反対向きの入力で止まった後は、その入力の向きへ動き出す。
        /// average なら区間の平均速度、そうでなければ終わりの速度を返す。
        /// </summary>
        private static float PredictedForward(float initialSpeed, float throttle, float steer, float brake, float span,
            float mass, float driveTorque, float brakeTorque, float idleBrakeTorque,
            float maxForwardSpeed, float maxReverseSpeed, float wheelRadius, bool average)
        {
            const int steps = 16;
            float step = span / steps;
            float speed = initialSpeed;
            float distance = 0f;
            for (int index = 0; index < steps; index++)
            {
                float drive = YakimaTankVehicle.CalculateDriveTorque(throttle, speed, driveTorque, maxForwardSpeed, maxReverseSpeed);
                float braking = YakimaTankVehicle.CalculateBrakeTorque(throttle, steer, brake, speed, brakeTorque, idleBrakeTorque);
                float driveAcceleration = drive / wheelRadius / mass;
                float brakeDeceleration = YakimaTankVehicle.BrakeDeceleration(braking, wheelRadius, mass);
                float acceleration;
                if (speed > 0f)
                {
                    acceleration = driveAcceleration - brakeDeceleration;
                }
                else if (speed < 0f)
                {
                    acceleration = driveAcceleration + brakeDeceleration;
                }
                else if (Mathf.Abs(driveAcceleration) <= brakeDeceleration)
                {
                    acceleration = 0f;
                }
                else
                {
                    acceleration = driveAcceleration - Mathf.Sign(driveAcceleration) * brakeDeceleration;
                }

                float next = speed + acceleration * step;
                // 制動と、反対向き入力の止める分では 0 を越えない。0.5 m/s 以下まで落ちたら駆動が効き、入力の向きへ出る。
                if (speed > 0f && next < 0f && (throttle >= -InputDeadZone || speed > 0.5f))
                {
                    next = 0f;
                }
                else if (speed < 0f && next > 0f && (throttle <= InputDeadZone || speed < -0.5f))
                {
                    next = 0f;
                }

                if (throttle > InputDeadZone && speed < maxForwardSpeed && next > maxForwardSpeed)
                {
                    next = maxForwardSpeed;
                }
                else if (throttle < -InputDeadZone && speed > -maxReverseSpeed && next < -maxReverseSpeed)
                {
                    next = -maxReverseSpeed;
                }

                distance += (speed + next) * 0.5f * step;
                speed = next;
            }

            return average ? distance / span : speed;
        }

        /// <summary>
        /// 旋回の速さ（度/秒）を操舵で進める。操舵が中立なら受けた旋回を保つ（車両も入力がない間は物理の回転を残す）。
        /// average なら区間の平均、そうでなければ終わりの値を返す。
        /// </summary>
        private static float PredictedYawRate(float initialYawRate, float steer, float span,
            float maxTurnRate, float turnAcceleration, bool average)
        {
            if (!(steer >= -1f && steer <= 1f) || Mathf.Abs(steer) <= InputDeadZone
                || !(maxTurnRate >= 0f && maxTurnRate <= float.MaxValue)
                || !(turnAcceleration >= 0f && turnAcceleration <= float.MaxValue) || !(span > 0f))
            {
                return initialYawRate;
            }

            float final = YakimaTankVehicle.CalculateYawRate(initialYawRate, steer, maxTurnRate, turnAcceleration, span);
            if (!average)
            {
                return final;
            }

            // 目標へ途中で届く区間は、届くまでと届いた後で分けて積分する（単純な平均だと過小になる）。
            float target = Mathf.Clamp(steer, -1f, 1f) * maxTurnRate;
            float reach = turnAcceleration > 0f ? Mathf.Abs(target - initialYawRate) / turnAcceleration : span;
            if (reach >= span)
            {
                return (initialYawRate + final) * 0.5f;
            }

            return ((initialYawRate + target) * 0.5f * reach + target * (span - reach)) / span;
        }

        /// <summary>履歴の最後に足し、新しい数を返す。いっぱいなら一番古いものを捨てて詰める。</summary>
        public static int PushHistory(float[] times, Vector3[] positions, Quaternion[] rotations, Vector3[] velocities, Vector3[] angularVelocities,
            bool[] stops, float[] throttles, float[] steers, float[] brakes, float[] engineRpms, bool[] extensionValid,
            int count, float time, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, bool stopped,
            float throttle, float steer, float brake, float engineRpm, bool validExtension)
        {
            int capacity = times.Length;
            if (count >= capacity)
            {
                for (int index = 1; index < capacity; index++)
                {
                    times[index - 1] = times[index];
                    positions[index - 1] = positions[index];
                    rotations[index - 1] = rotations[index];
                    velocities[index - 1] = velocities[index];
                    angularVelocities[index - 1] = angularVelocities[index];
                    stops[index - 1] = stops[index];
                    throttles[index - 1] = throttles[index];
                    steers[index - 1] = steers[index];
                    brakes[index - 1] = brakes[index];
                    engineRpms[index - 1] = engineRpms[index];
                    extensionValid[index - 1] = extensionValid[index];
                }

                count = capacity - 1;
            }

            times[count] = time;
            positions[count] = position;
            rotations[count] = rotation;
            velocities[count] = velocity;
            angularVelocities[count] = angularVelocity;
            stops[count] = stopped;
            throttles[count] = throttle;
            steers[count] = steer;
            brakes[count] = brake;
            engineRpms[count] = engineRpm;
            extensionValid[count] = validExtension;
            return count + 1;
        }

        /// <summary>世代が変わったら履歴を捨てる（前のオーナー・前の位置の状態と混ぜない）。</summary>
        public static int KeepHistory(int epoch, int historyEpoch, int count)
        {
            return epoch == historyEpoch ? count : 0;
        }

        /// <summary>
        /// オーナー以外の表示用の速度（角速度にも使う。仕様書 0.7.0 の 1.1）。最新の受けた状態の値。
        /// 最新の状態が止まった印のとき、表示の時刻が最新の状態の時刻を先読みの上限より過ぎたとき（表示も止まっている）、状態がないときは 0。
        /// </summary>
        public static Vector3 DisplayVelocity(bool hasState, Vector3 latestVelocity, bool stopped, float displayTime, float latestTime, float maxExtrapolation)
        {
            return hasState && !stopped && displayTime - latestTime <= maxExtrapolation ? latestVelocity : Vector3.zero;
        }

        public static Vector3 SamplePosition(float[] times, Vector3[] positions, Vector3[] velocities, bool[] stops, int count, float time, float maxExtrapolation)
        {
            int segment = FindSegment(times, count, time);
            if (segment < 0)
            {
                return positions[0];
            }

            int latest = count - 1;
            if (segment == latest)
            {
                return stops[latest]
                    ? positions[latest]
                    : ExtrapolatePosition(positions[latest], velocities[latest], time - times[latest], maxExtrapolation);
            }

            return Hermite(positions[segment], velocities[segment], times[segment],
                positions[segment + 1], velocities[segment + 1], times[segment + 1], time);
        }

        public static Quaternion SampleRotation(float[] times, Quaternion[] rotations, Vector3[] angularVelocities, bool[] stops, int count, float time, float maxExtrapolation)
        {
            int segment = FindSegment(times, count, time);
            if (segment < 0)
            {
                return rotations[0];
            }

            int latest = count - 1;
            if (segment == latest)
            {
                return stops[latest]
                    ? rotations[latest]
                    : ExtrapolateRotation(rotations[latest], angularVelocities[latest], time - times[latest], maxExtrapolation);
            }

            return SlerpBetween(rotations[segment], times[segment], rotations[segment + 1], times[segment + 1], time);
        }

        /// <summary>
        /// 表示する時刻。SimulationTime から求めた遅れが範囲の内ならそれを使い、外なら時間軸が違うとみなして、
        /// 今の時刻から送る間隔の 2 倍を引く。最新の送った時刻を基準にする案は採らない。届かない間に時刻が進まず、最後の状態まで再生されないため。
        /// </summary>
        public static float DisplayTime(float simulationTime, float now, float sendInterval)
        {
            float delay = now - simulationTime;
            return delay >= 0f && delay <= MaxSimulationDelay ? simulationTime : now - 2f * sendInterval;
        }

        /// <summary>保留を書く番号。同じ人の保留は新しい時刻のときだけ置き換え（古ければ -1）、なければ空きか、一番前に受けたもの。</summary>
        public static int StoreHold(int[] senders, float[] received, float[] times, int count, int sender, float sendTime, float now)
        {
            int existing = FindHold(senders, count, sender);
            if (existing >= 0)
            {
                return sendTime > times[existing] ? existing : -1;
            }

            if (count < senders.Length)
            {
                return count;
            }

            int oldest = 0;
            for (int index = 1; index < count; index++)
            {
                if (received[index] < received[oldest])
                {
                    oldest = index;
                }
            }

            return oldest;
        }

        public static int FindHold(int[] senders, int count, int sender)
        {
            for (int index = 0; index < count; index++)
            {
                if (senders[index] == sender)
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>保留を使うか。受けてから期限の内・使った状態より新しい・適用済みの番号が受理済みより小さくない。</summary>
        public static bool HoldUsable(float holdSendTime, float holdReceived, float now, float lastUsedTime, int holdResetApplied, int acceptedResetApplied)
        {
            return now - holdReceived <= HoldLifetime && holdSendTime > lastUsedTime
                   && YakimaTankResetController.IsAppliedValid(holdResetApplied, acceptedResetApplied);
        }

        /// <summary>相手の状態から接触を計算するか。停止の印の状態は古くても使う（止まった車両は 1 回しか送らない）。</summary>
        public static int ContactStatus(bool hasState, bool stopped, float age)
        {
            if (!hasState)
            {
                return ContactNone;
            }

            return stopped || age <= ContactMaxAge ? ContactUse : ContactStale;
        }

        public static Vector3 ContactPosition(Vector3 position, Vector3 velocity, bool stopped, float age, float maxExtrapolation)
        {
            return stopped ? position : ExtrapolatePosition(position, velocity, age, maxExtrapolation);
        }

        public static Quaternion ContactRotation(Quaternion rotation, Vector3 angularVelocity, bool stopped, float age, float maxExtrapolation)
        {
            return stopped ? rotation : ExtrapolateRotation(rotation, angularVelocity, age, maxExtrapolation);
        }

        public static Vector3 ContactVelocity(Vector3 velocity, bool stopped)
        {
            return stopped ? Vector3.zero : velocity;
        }

        /// <summary>
        /// 水平面での箱の重なり。自分を動かして離す水平の向き × 深さを返し、重ならなければ 0。
        /// Physics.ComputePenetration は使わない。オーナー以外の画面の相手のコライダーは無効で、無効なコライダーとは計算できない（仕様書 0.4.0 の 1.8）。
        /// 向きの候補は、2 つの箱の前後と左右の軸を水平面に写した 4 つ。傾いた箱を写した形の辺の向きまでは見ない（簡易の判定）。
        /// </summary>
        public static Vector3 HorizontalPenetration(Vector3 center, Quaternion rotation, Vector3 half, Vector3 otherCenter, Quaternion otherRotation, Vector3 otherHalf)
        {
            Vector3 right = rotation * Vector3.right;
            Vector3 up = rotation * Vector3.up;
            Vector3 forward = rotation * Vector3.forward;
            Vector3 otherRight = otherRotation * Vector3.right;
            Vector3 otherUp = otherRotation * Vector3.up;
            Vector3 otherForward = otherRotation * Vector3.forward;
            Vector3 offset = center - otherCenter;

            float height = BoxExtent(right, up, forward, half, Vector3.up) + BoxExtent(otherRight, otherUp, otherForward, otherHalf, Vector3.up);
            if (Mathf.Abs(offset.y) >= height)
            {
                return Vector3.zero;
            }

            Vector3 best = Vector3.zero;
            float bestDepth = float.MaxValue;
            for (int index = 0; index < 4; index++)
            {
                Vector3 candidate = index == 0 ? right : index == 1 ? forward : index == 2 ? otherRight : otherForward;
                Vector3 axis = new Vector3(candidate.x, 0f, candidate.z);
                float length = axis.magnitude;
                if (length < 1e-4f)
                {
                    // 横倒しで、その軸が真上を向いている。水平の向きにならない。
                    continue;
                }

                axis /= length;
                float along = Vector3.Dot(offset, axis);
                float depth = BoxExtent(right, up, forward, half, axis) + BoxExtent(otherRight, otherUp, otherForward, otherHalf, axis) - Mathf.Abs(along);
                if (depth <= 0f)
                {
                    return Vector3.zero;
                }

                if (depth < bestDepth)
                {
                    bestDepth = depth;
                    best = along < 0f ? -axis : axis;
                }
            }

            return bestDepth == float.MaxValue ? Vector3.zero : best * bestDepth;
        }

        /// <summary>箱をその向きに写したときの、中心から端までの長さ。</summary>
        public static float BoxExtent(Vector3 right, Vector3 up, Vector3 forward, Vector3 half, Vector3 axis)
        {
            return Mathf.Abs(Vector3.Dot(right, axis)) * half.x + Mathf.Abs(Vector3.Dot(up, axis)) * half.y + Mathf.Abs(Vector3.Dot(forward, axis)) * half.z;
        }

        /// <summary>
        /// 止める分。自分が相手へ寄る速さのうち、相手が逃げる速さを超えた分だけを消す。
        /// 相手が寄って来る速さは写さない。遅れて届いた相手の速さを写すと、ぶつけられた側が飛ばされ、遅れの分だけ反動が増える。
        /// </summary>
        public static Vector3 ContactStopChange(Vector3 velocity, Vector3 otherVelocity, Vector3 normal, float stopRate, float deltaTime)
        {
            float approach = Mathf.Max(0f, -Vector3.Dot(velocity, normal) - Mathf.Max(0f, -Vector3.Dot(otherVelocity, normal)));
            return normal * Mathf.Min(approach, approach * stopRate * deltaTime);
        }

        /// <summary>押し返す加速。深さに比例し、上限で止める。</summary>
        public static Vector3 ContactPush(Vector3 normal, float depth, float pushStrength, float maxPush)
        {
            return normal * Mathf.Min(pushStrength * Mathf.Max(0f, depth), maxPush);
        }

        /// <summary>相手ごとの分の合計。押し返す加速の合計だけを上限で切る。</summary>
        public static Vector3 ContactTotalChange(Vector3 stop, Vector3 push, float maxPush, float deltaTime)
        {
            return stop + Vector3.ClampMagnitude(push, maxPush) * deltaTime;
        }

        public static bool IsMoving(float speed, float turnRate, bool hasInput)
        {
            return hasInput || speed >= MovingSpeed || turnRate >= MovingTurnRate;
        }

        public static bool HasDrifted(Vector3 sentPosition, Quaternion sentRotation, Vector3 position, Quaternion rotation)
        {
            return Vector3.Distance(sentPosition, position) >= DriftDistance || Quaternion.Angle(sentRotation, rotation) >= DriftAngle;
        }

        /// <summary>
        /// 送るか。pending は「すぐに送る」（乗った・降りた・所有権・最初の位置）と「詰まりが解けたら最新を 1 回」の印。
        /// 止まっている間は停止の印で送り、印を落とさない。
        /// </summary>
        public static int DecideSend(bool moving, float stillTime, bool stopSent, float sinceRequest, float interval, bool drifted, bool clogged, bool pending)
        {
            if (clogged)
            {
                return SendNone;
            }

            bool stopped = !moving && stillTime >= StopDelay;
            if (pending)
            {
                return stopped ? SendStop : SendMoving;
            }

            if (moving)
            {
                return stopSent || sinceRequest >= interval ? SendMoving : SendNone;
            }

            if (!stopped)
            {
                return sinceRequest >= interval ? SendMoving : SendNone;
            }

            return !stopSent || drifted ? SendStop : SendNone;
        }
    }
}
