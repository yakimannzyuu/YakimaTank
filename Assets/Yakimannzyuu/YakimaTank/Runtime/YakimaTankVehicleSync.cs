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
    /// 計算は静的な関数に分けて EditMode で確かめる。
    /// 内部の責任（3A-5、Behaviour は増やさない。コンポーネント分割は負荷実測の後に判断する）：
    /// 送信（_UpdateOwner・_CaptureSendSample）／受信の検査（ClassifyState）／保留（_StoreHeldSample・_UseHeldSampleFor、Start 前の候補も同じ標本）／
    /// 履歴（_AddSampleToHistory。検査済みの標本だけが入る）／補間（_InterpolatedPosition・_InterpolatedRotation。表示する時刻で読む）／
    /// 接触（_UpdateContactPose・_ContactVelocityChange。今の時刻で読む）。補間と接触は履歴を読むだけで、予測値を履歴へ戻さない。
    /// 標本は（世代・送った時刻・位置・向き・速度・角速度・停止の印・運転手・適用済みの番号）の一組で、保留・Start 前・履歴で同じ並びを使う。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class YakimaTankVehicleSync : UdonSharpBehaviour
    {
        /// <summary>2 は #7 の適用済みの番号（syncResetApplied）を足した形式。</summary>
        public const byte SyncFormat = 2;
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
        private RigidbodyInterpolation _ownerInterpolation = RigidbodyInterpolation.None;

        // 接触：ルートから見た車体の箱の中心と向き（始まるときに覚える）
        private bool _hasBox;
        private Vector3 _boxLocalCenter;
        private Quaternion _boxLocalRotation = Quaternion.identity;

        // 送信（Send）
        private float _stillTime;
        private bool _stopSent;
        private bool _sendingStop;
        private bool _pendingSend;
        private bool _awaitingSerialization;
        private float _lastRequestTime = float.NegativeInfinity;
        private bool _hasSent;
        private Vector3 _sentPosition;
        private Quaternion _sentRotation = Quaternion.identity;

        // 履歴（History。検査済みの標本だけ）
        private float _lastUsedTime = float.NegativeInfinity;
        private int _historyEpoch;
        private bool _snapNext = true;
        private int _historyCount;
        private float[] _historyTimes = new float[HistorySize];
        private Vector3[] _historyPositions = new Vector3[HistorySize];
        private Quaternion[] _historyRotations = new Quaternion[HistorySize];
        private Vector3[] _historyVelocities = new Vector3[HistorySize];
        private Vector3[] _historyAngulars = new Vector3[HistorySize];
        private bool[] _historyStops = new bool[HistorySize];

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
                epoch++;
                if (driverId != NoPlayer && !Utilities.IsValid(VRCPlayerApi.GetPlayerById(driverId)))
                {
                    driverId = NoPlayer;
                }
            }

            _stillTime = 0f;
            _stopSent = false;
            _pendingSend = true;
            _ApplyIgnores();
            _TakeResetBaseline();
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
        private void _TakeResetBaseline()
        {
            resetApplied = YakimaTankResetController.ResetBaseline(resetApplied);
            resetApplying = resetApplied;
        }

        /// <summary>受付が、この端末が知った R を知らせる。オーナーでなくても覚えておき、オーナーになったときに適用する。</summary>
        public void _OnResetRequested(int requestValue)
        {
            if (requestValue > resetRequest)
            {
                resetRequest = requestValue;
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

            bool hasInput = Mathf.Abs(vehicle.throttleInput) > InputDeadZone || Mathf.Abs(vehicle.steerInput) > InputDeadZone;
            bool moving = IsMoving(body.velocity.magnitude, body.angularVelocity.magnitude * Mathf.Rad2Deg, hasInput);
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
            if (action == SendNone)
            {
                return;
            }

            _sendingStop = action == SendStop;
            _stopSent = _sendingStop;
            _pendingSend = false;
            _awaitingSerialization = true;
            _lastRequestTime = now;
            requestedCount++;
            RequestSerialization();
        }

        public override void OnPreSerialization()
        {
            if (!isOwnerMode || !Utilities.IsValid(body))
            {
                return;
            }

            _CaptureSendSample();
        }

        /// <summary>送信（3A-5）：送る直前に、今の物理の状態を形式2の標本として同期変数へ写す。適用済みの番号も同じ標本に載せる。</summary>
        private void _CaptureSendSample()
        {
            syncFormat = SyncFormat;
            syncEpoch = epoch;
            syncPosition = body.position;
            syncRotation = body.rotation;
            syncVelocity = body.velocity;
            syncAngularVelocity = body.angularVelocity;
            syncStopped = _sendingStop;
            syncDriver = driverId;
            syncSender = _LocalPlayerId();
            syncResetApplied = resetApplied;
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
                incomingSendTime, _lastUsedTime, syncSender, ownerId, syncResetApplied, resetApplied);
            if (kind == StateReject)
            {
                rejectedCount++;
                return;
            }

            Quaternion rotation = syncRotation.normalized;
            if (kind == StateHold)
            {
                _StoreHeldSample(syncSender, incomingSendTime, Time.realtimeSinceStartup, syncEpoch, syncPosition, rotation, syncVelocity, syncAngularVelocity, syncStopped, syncDriver,
                    syncResetApplied);
                return;
            }

            _UseState(syncEpoch, incomingSendTime, syncPosition, rotation, syncVelocity, syncAngularVelocity, syncStopped, syncDriver, syncResetApplied);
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
            int kind = ClassifyState(syncFormat, syncPosition, syncRotation, syncVelocity, syncAngularVelocity,
                incomingSendTime, lastUsed, syncSender, ownerId, syncResetApplied, accepted);
            if (kind == StateReject)
            {
                rejectedCount++;
                return;
            }

            _earlyReceived = true;
            Quaternion rotation = syncRotation.normalized;
            float now = Time.realtimeSinceStartup;
            if (kind == StateHold)
            {
                _StoreHeldSample(syncSender, incomingSendTime, now, syncEpoch, syncPosition, rotation, syncVelocity, syncAngularVelocity, syncStopped, syncDriver, syncResetApplied);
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
                    _UseState(_earlyEpoch, _earlyTime, _earlyPosition, _earlyRotation, _earlyVelocity, _earlyAngular, _earlyStopped, _earlyDriver, _earlyResetApplied);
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
                _earlyResetApplied);
        }

        /// <summary>
        /// 検査済みの標本を受け付ける（通常受信・Start 前の候補・保留のどれもここを通る）。適用済みの番号と運転手を標本から写し、
        /// 標本そのものは履歴へ渡す。世代が変われば履歴は捨てられ、次の表示は補間せずに置く。
        /// </summary>
        private void _UseState(int stateEpoch, float sendTime, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, bool stopped, int driver,
            int applied)
        {
            resetApplied = applied;
            resetApplying = applied;
            _AddSampleToHistory(stateEpoch, sendTime, position, rotation, velocity, angularVelocity, stopped);
            driverId = Utilities.IsValid(VRCPlayerApi.GetPlayerById(driver)) ? driver : NoPlayer;
            _NotifyBoarding();
        }

        /// <summary>履歴（3A-5）：検査済みの標本だけを入れる。補間・接触の予測値はここへ戻さない。</summary>
        private void _AddSampleToHistory(int stateEpoch, float sendTime, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity,
            bool stopped)
        {
            int kept = KeepHistory(stateEpoch, _historyEpoch, _historyCount);
            if (kept != _historyCount)
            {
                _snapNext = true;
            }

            _historyEpoch = stateEpoch;
            epoch = stateEpoch;
            _historyCount = PushHistory(_historyTimes, _historyPositions, _historyRotations, _historyVelocities, _historyAngulars, _historyStops,
                kept, sendTime, position, rotation, velocity, angularVelocity, stopped);
            _lastUsedTime = sendTime;
        }

        private void _StoreHeldSample(int sender, float sendTime, float received, int stateEpoch, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, bool stopped,
            int driver, int applied)
        {
            int index = StoreHold(_holdSenders, _holdReceived, _holdTimes, _holdCount, sender, sendTime, received);
            if (index < 0)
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
            _holdCount = Mathf.Max(_holdCount, index + 1);
        }

        /// <summary>
        /// 所有権が移った相手の保留があれば、使えるときは履歴を捨ててすぐに置き、使っても使わなくても消す。ほかの人の保留は残す。
        /// 保留した後に、より新しい適用済みの番号を受けていれば使わない（所有者の変更だけを根拠に古い結果へ戻さない）。
        /// </summary>
        private void _UseHeldSampleFor(int owner)
        {
            int index = FindHold(_holdSenders, _holdCount, owner);
            if (index < 0)
            {
                return;
            }

            if (HoldUsable(_holdTimes[index], _holdReceived[index], Time.realtimeSinceStartup, _lastUsedTime, _holdResetApplied[index], resetApplied))
            {
                _ResetHistory();
                _UseState(_holdEpochs[index], _holdTimes[index], _holdPositions[index], _holdRotations[index],
                    _holdVelocities[index], _holdAngulars[index], _holdStops[index], _holdDrivers[index], _holdResetApplied[index]);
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
            }
            else
            {
                float display = DisplayTime(Networking.SimulationTime(gameObject), Time.realtimeSinceStartup, sendInterval);
                position = _InterpolatedPosition(display);
                rotation = _InterpolatedRotation(display);
            }

            body.transform.SetPositionAndRotation(position, rotation);
        }

        /// <summary>補間（3A-5）：履歴を表示する時刻で読む。接触用の今の時刻の読みとは分ける。</summary>
        private Vector3 _InterpolatedPosition(float displayTime)
        {
            return SamplePosition(_historyTimes, _historyPositions, _historyVelocities, _historyStops, _historyCount, displayTime, maxExtrapolation);
        }

        private Quaternion _InterpolatedRotation(float displayTime)
        {
            return SampleRotation(_historyTimes, _historyRotations, _historyAngulars, _historyStops, _historyCount, displayTime, maxExtrapolation);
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
            return DisplayVelocity(_historyCount > 0, angular ? _historyAngulars[latest] : _historyVelocities[latest], _historyStops[latest], display,
                _historyTimes[latest], maxExtrapolation);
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
        /// </summary>
        public static int ClassifyState(byte format, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity,
            float sendTime, float lastUsedTime, int sender, int owner, int resetApplied, int acceptedResetApplied)
        {
            // 比べ方を「範囲の内なら通す」にして、NaN（どの比べ方も false）と無限大を同じ所で弾く。
            bool valid = format == SyncFormat
                         && YakimaTankResetController.IsAppliedValid(resetApplied, acceptedResetApplied)
                         && Mathf.Abs(position.x) <= MaxPosition && Mathf.Abs(position.y) <= MaxPosition && Mathf.Abs(position.z) <= MaxPosition
                         && Mathf.Abs(Mathf.Sqrt(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w) - 1f) <= RotationTolerance
                         && velocity.magnitude <= MaxSpeed
                         && angularVelocity.magnitude <= MaxAngularSpeed
                         && sendTime > lastUsedTime
                         && sender != NoPlayer;
            if (!valid)
            {
                return StateReject;
            }

            return sender == owner ? StateUse : StateHold;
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

        /// <summary>履歴の最後に足し、新しい数を返す。いっぱいなら一番古いものを捨てて詰める。</summary>
        public static int PushHistory(float[] times, Vector3[] positions, Quaternion[] rotations, Vector3[] velocities, Vector3[] angularVelocities,
            bool[] stops, int count, float time, Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, bool stopped)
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
                }

                count = capacity - 1;
            }

            times[count] = time;
            positions[count] = position;
            rotations[count] = rotation;
            velocities[count] = velocity;
            angularVelocities[count] = angularVelocity;
            stops[count] = stopped;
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
