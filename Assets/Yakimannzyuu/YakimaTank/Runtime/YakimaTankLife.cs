using UdonSharp;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 生存の状態（仕様書 0.6.0）。ルートに置き、車体のオーナーが書く（所有権の移動が車体と同時に済む）。
    /// HP・復活の世代・撃った車両ごとに処理した命中・全車両リセットの適用済みの番号（#7）を、変わったときだけ送る。車体の同期に混ぜないのは、送る頻度が違うため。
    /// 撃った人のクライアントが命中の申告をオーナーへ送り、オーナーが確かめて HP を引く。0 で破壊、待ち時間の後に最初の位置で復活する。
    /// 全体リセット（#7）は、復活と同じ本体で世代・HP・待ち時間を戻す（車体は車体の同期が戻す）。
    /// HP のバーは、各クライアントが同期変数の HP から長さを決める（同期しない見た目）。計算は静的な関数に分けて EditMode で確かめる。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class YakimaTankLife : UdonSharpBehaviour
    {
        /// <summary>2 は #7 の適用済みの番号（syncResetApplied）を足した形式。</summary>
        public const byte SyncFormat = 2;
        public const int NoPlayer = -1;

        /// <summary>送れなかった状態を送り直すまでの間（秒）。</summary>
        public const float RetryDelay = 0.5f;

        /// <summary>シーンの車両の一覧をまだ知らない（一覧が始まる前）。受けた配列の長さを、シーンの車両の数と比べない。</summary>
        public const int UnknownCount = -1;

        /// <summary>
        /// 命中の申告の 1 秒あたりの回数の上限。既定は 5、最大は 100（SDK 3.10.6 の Udon Graph の検証）。
        /// 装填の時間は送る間隔（既定 0.1 秒）より長いので、1 台が撃てるのは 1 秒に 10 発まで。その全部が当たっても届かない値にする。
        /// 上限を数える単位（送る側ごとか、受ける側の合計か）と、超えた分が遅れて届くのか捨てられるのかは、まだ確かめていない（VRChat で確かめる）。
        /// </summary>
        public const int MaxHitsPerSecond = 10;

        // 申告を確かめた結果。番号は仕様書 0.6.0 の 1.2 の項目とは別（確かめる順番が違う）。
        public const int HitUse = 0;
        public const int HitNotOwner = 1;
        public const int HitWrongSender = 2;
        public const int HitBadShooter = 3;
        public const int HitOldGeneration = 4;
        public const int HitDestroyed = 5;
        public const int HitDuplicate = 6;
        public const int HitBadNumber = 7;

        [Header("HP・復活（Play 中に再適用できる）")]
        [Tooltip("最大 HP。整数に四捨五入して使う。Play 中に変えると、次の復活で最大になる")]
        public float maxHealth = 100f;

        [Tooltip("破壊から復活までの待ち時間（秒）")]
        public float respawnDelay = 5f;

        [Header("生成で決まる値")]
        public YakimaTankVehicle vehicle;
        public YakimaTankVehicleSync vehicleSync;
        public YakimaTankSeat seat;
        public YakimaTankWeaponSync weapon;

        /// <summary>この車両の演出の Udon。破壊と表示の初期化を渡す先（#15 の S6）。生成が入れる。なければ（演出のない車両）表示の初期化は保留のまま残る。</summary>
        public YakimaTankVehicleEffects effects;

        /// <summary>HP のバー。各クライアントが自分の頭の方へ向ける。</summary>
        public Transform healthBar;

        /// <summary>HP のバーの中身の左端。左右の拡大で長さを表す。</summary>
        public Transform healthFill;

        [Header("同期変数")]
        [UdonSynced] public byte syncFormat = SyncFormat;

        /// <summary>負の値で始める。オーナーが一度も送っていない状態は、受ける側の確かめで弾かれる。</summary>
        [UdonSynced] public int syncHealth = -1;
        [UdonSynced] public int syncRespawnGeneration;
        [UdonSynced] public int[] syncHitPlayers = new int[0];
        [UdonSynced] public int[] syncHitNumbers = new int[0];

        /// <summary>この領域が最後に適用した全体の要求番号（#7 の R）。HP・世代と同じ送信で送る。既定値の -1 は、オーナーが一度も送っていない。</summary>
        [UdonSynced] public int syncResetApplied = YakimaTankResetController.Unknown;

        /// <summary>受けた状態の送った時刻（受ける側の Time.realtimeSinceStartup の軸）。OnDeserialization が入れる。</summary>
        public float incomingSendTime;

        /// <summary>最後に送れた状態の大きさ（バイト。VRChat が知らせる値）。デバッグ UI が出す。</summary>
        public int lastSentBytes;

        /// <summary>受けた命中の申告。ReceiveHit が入れる。PlayMode のテストは、ここへ入れて _AcceptHit を呼ぶ。</summary>
        public int incomingHitPlayer = NoPlayer;
        public int incomingHitShooter;
        public int incomingHitNumber;
        public int incomingHitGeneration;

        [Header("状態（実行中に変わる）")]
        public bool isOwnerMode;
        public int health = 1;
        public int respawnGeneration;

        /// <summary>撃った車両（シーンの車両の番号）ごとに、最後に処理した命中の撃った人のプレイヤー ID と発射の番号。</summary>
        public int[] hitPlayers = new int[0];
        public int[] hitNumbers = new int[0];

        public float respawnTimer;
        public int acceptedHits;
        public int rejectedHits;
        public int lastHitResult = HitUse;
        public int requestedCount;
        public int rejectedCount;

        /// <summary>表示の初期化（<see cref="_ResetPresentation"/>）を最後に求めた復活の世代。presentationRequests が 0 の間は使わない。</summary>
        public int presentationGeneration;

        /// <summary>表示の初期化を求めた数。有効な基準ができたときと、世代が変わったときだけ 1 つ増える。</summary>
        public int presentationRequests;

        /// <summary>
        /// 求めた表示の初期化を、まだ表示先へ渡していない。表示先の準備ができるまで、最新の世代の 1 件だけを残す。
        /// 表示先（演出の Udon、<see cref="effects"/>）へ渡したら下ろす。表示先がなければ立ったまま残る。
        /// </summary>
        public bool presentationPending;

        /// <summary>受付から知らされた最新の R。同期しない（受付の R から各端末が知る）。</summary>
        [Header("全体リセット（#7。実行中に変わる）")]
        public int resetRequest;

        /// <summary>この領域が適用を終えた R。ほかの人は受けた値。-1 は未知（状態を受けていない）で、完了に数えない。</summary>
        public int resetApplied = YakimaTankResetController.Unknown;

        /// <summary>適用を始めた R。同じ R で初期化を 2 回呼ばないために覚える。</summary>
        public int resetApplying = YakimaTankResetController.Unknown;

        /// <summary>適用を始めた数（テストと確かめ用）。</summary>
        public int resetStarts;

        private bool _started;

        // 状態の基準の由来（#6 P1-1。YakimaTankResetController の Baseline…）と、Start の前にほかの人の状態か所有権の通知が届いた印。同期しない。
        private int _baseline = YakimaTankResetController.BaselineUnknown;
        private bool _foreignBeforeStart;
        private bool _retryScheduled;
        private bool _hasState;
        private float _lastUsedTime = float.NegativeInfinity;

        private void Start()
        {
            _started = true;
            if (!_hasState)
            {
                health = MaxHealthPoints(maxHealth);
            }

            if (_IsLocalOwner())
            {
                isOwnerMode = true;
                _TakeResetBaseline(false);
                _RequestSend();
            }

            // 表示の初期化より先に要求を照合する。Start の前に知った R を適用するなら、表示には適用後の最新の世代だけを求める（FX-RST-01）。
            _CheckReset();
            _ResetPresentation();
            _UpdateBar();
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

        public override void OnOwnershipTransferred(VRCPlayerApi player)
        {
            if (!_started)
            {
                _foreignBeforeStart = true;
                return;
            }

            if (_IsLocalOwner())
            {
                if (!isOwnerMode)
                {
                    // 同期変数の HP と処理した命中を、適用済みの番号と一組で引き継ぐ。復活の待ち時間は最初から数え直す。
                    isOwnerMode = true;
                    respawnTimer = 0f;
                    _TakeResetBaseline(true);
                    _CheckReset();
                }
            }
            else
            {
                isOwnerMode = false;
                resetApplying = resetApplied;
            }
        }

        /// <summary>
        /// オーナーになったときの適用済みの番号。受けた状態があればその番号を引き継ぐ。受けずにオーナーになった（初代のオーナーを含む）なら、
        /// 初期基準の 0 から始め、知っている R は未適用として適用する（初期化の回数は、同期で確かめた論理状態に対して数える）。
        /// </summary>
        private void _TakeResetBaseline(bool takeOver)
        {
            _baseline = YakimaTankResetController.OwnerBaseline(_baseline, takeOver, _foreignBeforeStart || YakimaTankResetController.HasEarlierPlayer());
            resetApplied = YakimaTankResetController.ResetBaseline(resetApplied);
            resetApplying = resetApplied;
        }

        /// <summary>この領域の状態の基準の由来（<see cref="YakimaTankResetController"/> の Baseline…）。Start の前は、状態を受けていても未知。</summary>
        public int _GetBaseline()
        {
            return _started ? _baseline : YakimaTankResetController.BaselineUnknown;
        }

        /// <summary>
        /// 有効な状態の基準を確立しているか（#6 P1-1）。true のときだけ、health・respawnGeneration・<see cref="_IsDestroyed"/> を現況として読む。
        /// HP 0 は有効な破壊の状態で、未確定ではない。受ける前の仮の最大 HP は、値だけでは現況と見分けられないので、ここで分ける。
        /// </summary>
        public bool _HasConfirmedState()
        {
            return YakimaTankResetController.IsBaselineConfirmed(_GetBaseline());
        }

        /// <summary>基準が確定していて、指定の R をちょうど適用済みか（#7 の「以上」の照合とは別）。</summary>
        public bool _IsResetAppliedExactly(int exactRequest)
        {
            return YakimaTankResetController.IsRegionSettled(exactRequest, _GetBaseline(), resetApplied, resetApplying);
        }

        /// <summary>HP の表示の分母にする最大 HP（送る HP と同じ丸め）。この端末の設定の値で、基準が未確定でも読める。</summary>
        public int _GetMaxHealthPoints()
        {
            return MaxHealthPoints(maxHealth);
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
        /// 初期化の本体は通常の復活と共用する（_Renew：世代を 1 つ進め、最大 HP、復活の待ち時間 0。処理した命中は残す）。
        /// 破壊中なら待ち時間も 0 にして健在に戻すので、予定していた通常の復活は起きない（SPEC §5）。
        /// 車体は戻さない。車体の同期が自分の R で 1 回だけ戻す（SPEC §4 の二重のワープを避ける）。
        /// HP・世代と適用済みの番号を確定してから、既存の通知（_NotifyChanged）で表示の初期化の入口を通す（FX-RST-01）。
        /// </summary>
        public void _CheckReset()
        {
            if (!YakimaTankResetController.ShouldStartReset(_started, isOwnerMode && _IsLocalOwner(), resetRequest, resetApplied, resetApplying))
            {
                return;
            }

            resetApplying = resetRequest;
            resetStarts++;
            _Renew();
            _CompleteReset();
            _NotifyChanged(true);
        }

        /// <summary>初期化を終えたときに呼ぶ（_CheckReset が HP・世代を確定した直後）。始めた R を適用済みにして、HP・世代と同じ送信で送る。所有権を失っていたら書かない。</summary>
        public void _CompleteReset()
        {
            int completed = YakimaTankResetController.CompletedResetApplied(isOwnerMode, _IsLocalOwner(), resetApplying, resetApplied);
            if (completed == resetApplied)
            {
                return;
            }

            resetApplied = completed;
            _RequestSend();
        }

        /// <summary>破壊されている（HP が 0 以下）。</summary>
        public bool _IsDestroyed()
        {
            return health <= 0;
        }

        private void Update()
        {
            if (!_started || !isOwnerMode || !_IsDestroyed())
            {
                return;
            }

            respawnTimer += Time.deltaTime;
            if (IsRespawnDue(respawnTimer, respawnDelay))
            {
                _Respawn();
            }
        }

        private void LateUpdate()
        {
            _UpdateBar();
        }

        /// <summary>HP のバーの長さと向き。車両が動いた後（LateUpdate）に、自分の頭の方へ、傾けずに向ける。</summary>
        private void _UpdateBar()
        {
            if (Utilities.IsValid(healthFill))
            {
                healthFill.localScale = new Vector3(FillRatio(health, MaxHealthPoints(maxHealth)), 1f, 1f);
            }

            VRCPlayerApi local = Networking.LocalPlayer;
            if (!Utilities.IsValid(healthBar) || !Utilities.IsValid(local))
            {
                return;
            }

            Vector3 away = healthBar.position - local.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position;
            away.y = 0f;
            if (away.sqrMagnitude > 0.0001f)
            {
                healthBar.rotation = Quaternion.LookRotation(away, Vector3.up);
            }
        }

        /// <summary>
        /// 命中の申告の入口（オーナー宛ての引数つきのネットワークのイベント）。撃った車両の番号・発射の番号・撃った側が見ていた相手の復活の世代。
        /// 送った人は NetworkCalling.CallingPlayer で知る（申告に入れない）。確かめは _AcceptHit。
        /// </summary>
        [NetworkCallable(MaxHitsPerSecond)]
        public void ReceiveHit(int shooterIndex, int fireNumber, int targetGeneration)
        {
            VRCPlayerApi caller = NetworkCalling.CallingPlayer;
            incomingHitPlayer = Utilities.IsValid(caller) ? caller.playerId : NoPlayer;
            incomingHitShooter = shooterIndex;
            incomingHitNumber = fireNumber;
            incomingHitGeneration = targetGeneration;
            _AcceptHit();
        }

        /// <summary>
        /// 受けた申告（incomingHit…）を確かめて、通れば HP を引き、処理した命中を覚えて送る。外れたら使わずに数える。
        /// ClientSim はオーナー宛てのイベントをいつも自分で実行し、送った人も自分になるので、PlayMode のテストはここへ直接入れる。
        /// </summary>
        public void _AcceptHit()
        {
            _EnsureHitArrays();
            int shooter = incomingHitShooter;
            YakimaTankWeaponSync shooterWeapon = _ShooterWeapon(shooter);
            bool sender = Utilities.IsValid(shooterWeapon) && incomingHitPlayer != NoPlayer && _OwnerId(shooterWeapon.gameObject) == incomingHitPlayer;
            bool known = shooter >= 0 && shooter < hitPlayers.Length;
            int lastPlayer = known ? hitPlayers[shooter] : NoPlayer;
            int lastNumber = known ? hitNumbers[shooter] : -1;
            int ownIndex = Utilities.IsValid(vehicleSync) ? vehicleSync.vehicleIndex : -1;
            int result = ClassifyHit(_IsLocalOwner(), sender, shooter, ownIndex, _VehicleCount(), incomingHitGeneration, respawnGeneration, health,
                incomingHitPlayer, incomingHitNumber, lastPlayer, lastNumber);
            lastHitResult = result;
            if (result != HitUse || !known)
            {
                rejectedHits++;
                return;
            }

            // ダメージは、届いた数値でなく、撃った車両の武器の設定から求める。
            hitPlayers[shooter] = incomingHitPlayer;
            hitNumbers[shooter] = incomingHitNumber;
            health = ApplyDamage(health, shooterWeapon.damage);
            acceptedHits++;
            _RequestSend();
            _NotifyChanged(false);
        }

        /// <summary>復活。車体のオーナーが、破壊から待ち時間の後に行う。処理した命中はそのまま残す。</summary>
        private void _Respawn()
        {
            _Renew();
            if (Utilities.IsValid(vehicle))
            {
                vehicle._Respawn();
            }

            _RequestSend();
            _NotifyChanged(true);
        }

        /// <summary>
        /// 通常の復活と全体リセット（#7）が共用する初期化の本体。復活の世代を進めるのはここだけ（オーナーの初期化）で、
        /// ほかの端末は受けた世代を写す。世代を 1 つ進め、最大 HP、復活の待ち時間 0。
        /// </summary>
        private void _Renew()
        {
            respawnGeneration++;
            health = MaxHealthPoints(maxHealth);
            respawnTimer = 0f;
        }

        /// <summary>状態が変わったことを、座席（降ろす・乗車の判定）と武器（復活で自分の領域を戻す）と表示の初期化の入口へ知らせる。</summary>
        private void _NotifyChanged(bool respawned)
        {
            if (respawned && Utilities.IsValid(weapon))
            {
                weapon._OnRespawned();
            }

            if (Utilities.IsValid(seat))
            {
                seat._OnLifeChanged();
            }

            _ResetPresentation();
            _UpdateBar();
        }

        /// <summary>
        /// 表示の初期化の入口（#15 SPEC 1.2）。#7 は、この車両の HP・復活の世代・適用済みの番号を確定した後に、既存の通知（_NotifyChanged）から通す。同じ世代では初期化を求め直さない。
        /// 非オーナーが受ける前の Start の仮の最大 HP は基準にしない。受けた値ではなく、健在を見届けたことにならないため。
        /// Start の前に届いた状態は、届くたびには求めず、Start で最新の世代だけを求める。途中参加で過去の世代を表示に再演しないため。
        /// 基準があれば、同じ世代でも今の生死と世代を表示先へ渡す（状態の通知もここを通る）。表示先は初期化と破壊の表示を別に判定し、同じ世代の初期化と同じ撃破を繰り返さない。
        /// </summary>
        public void _ResetPresentation()
        {
            if (!_started || !(isOwnerMode || _hasState))
            {
                return;
            }

            if (presentationRequests == 0 || presentationGeneration != respawnGeneration)
            {
                presentationGeneration = respawnGeneration;
                presentationRequests++;
                presentationPending = true;
            }

            if (Utilities.IsValid(effects))
            {
                effects._ApplyLife();
                presentationPending = false;
            }
        }

        private void _RequestSend()
        {
            // 所有権を失った通知が届く前は、オーナーの印だけが残っている。
            if (!isOwnerMode || !_IsLocalOwner())
            {
                return;
            }

            requestedCount++;
            RequestSerialization();
        }

        /// <summary>シーンの車両の数。一覧をまだ知らなければ UnknownCount。</summary>
        private int _VehicleCount()
        {
            if (!Utilities.IsValid(vehicleSync) || !Utilities.IsValid(vehicleSync.registry) || vehicleSync.registry.vehicles == null)
            {
                return UnknownCount;
            }

            return vehicleSync.registry.vehicles.Length;
        }

        /// <summary>撃った車両の武器。番号が範囲の外なら null。</summary>
        private YakimaTankWeaponSync _ShooterWeapon(int index)
        {
            int count = _VehicleCount();
            if (index < 0 || index >= count)
            {
                return null;
            }

            YakimaTankVehicleSync shooter = vehicleSync.registry.vehicles[index];
            return Utilities.IsValid(shooter) ? shooter.weapon : null;
        }

        private int _OwnerId(GameObject target)
        {
            if (!Utilities.IsValid(Networking.LocalPlayer))
            {
                return NoPlayer;
            }

            VRCPlayerApi owner = Networking.GetOwner(target);
            return Utilities.IsValid(owner) ? owner.playerId : NoPlayer;
        }

        /// <summary>処理した命中の配列を、シーンの車両の数まで伸ばす（覚えた命中は残す）。一覧をまだ知らなければ何もしない。</summary>
        private void _EnsureHitArrays()
        {
            int count = _VehicleCount();
            if (count <= hitPlayers.Length)
            {
                return;
            }

            int[] players = new int[count];
            int[] numbers = new int[count];
            for (int index = 0; index < count; index++)
            {
                bool kept = index < hitPlayers.Length;
                players[index] = kept ? hitPlayers[index] : NoPlayer;
                numbers[index] = kept ? hitNumbers[index] : -1;
            }

            hitPlayers = players;
            hitNumbers = numbers;
        }

        public override void OnPreSerialization()
        {
            // 送る要求をした後に所有権が移っていることがあるので、送る直前にも実際のオーナーかを見る。
            if (!isOwnerMode || !_IsLocalOwner())
            {
                return;
            }

            _EnsureHitArrays();
            syncFormat = SyncFormat;
            syncHealth = health;
            syncRespawnGeneration = respawnGeneration;
            syncResetApplied = resetApplied;
            if (syncHitPlayers == null || syncHitPlayers.Length != hitPlayers.Length)
            {
                syncHitPlayers = new int[hitPlayers.Length];
                syncHitNumbers = new int[hitNumbers.Length];
            }

            for (int index = 0; index < hitPlayers.Length; index++)
            {
                syncHitPlayers[index] = hitPlayers[index];
                syncHitNumbers[index] = hitNumbers[index];
            }
        }

        /// <summary>
        /// 送れなかった状態は、少し置いて送り直す（HP・世代と組の適用済みの番号を落とさないため）。そのときに要求も照合し直す。
        /// 失敗が重なっても送り直しの予約は 1 つにまとめる。
        /// </summary>
        public override void OnPostSerialization(SerializationResult result)
        {
            if (!result.success)
            {
                if (!_retryScheduled)
                {
                    _retryScheduled = true;
                    SendCustomEventDelayedSeconds(nameof(_RetrySend), RetryDelay);
                }

                return;
            }

            lastSentBytes = result.byteCount;
        }

        public void _RetrySend()
        {
            _retryScheduled = false;
            _RequestSend();
            _CheckReset();
        }

        public override void OnDeserialization(DeserializationResult result)
        {
            incomingSendTime = result.sendTime;
            _AcceptState();
        }

        /// <summary>
        /// 受けた状態（同期変数と incomingSendTime）を確かめて使う。オーナーでは何もしない。
        /// Start の前に届いても使う（途中参加の最初の状態を落とさないため）。PlayMode のテストはここへ直接入れる。
        /// </summary>
        public void _AcceptState()
        {
            if (!_started)
            {
                _foreignBeforeStart = true;
            }

            if (_IsLocalOwner())
            {
                return;
            }

            isOwnerMode = false;
            int players = syncHitPlayers == null ? -1 : syncHitPlayers.Length;
            int numbers = syncHitNumbers == null ? -1 : syncHitNumbers.Length;
            if (!IsValidState(syncFormat, syncHealth, MaxHealthPoints(maxHealth), syncRespawnGeneration, players, numbers, _VehicleCount(),
                    syncResetApplied, resetApplied, incomingSendTime, _lastUsedTime))
            {
                rejectedCount++;
                return;
            }

            _hasState = true;
            _baseline = YakimaTankResetController.BaselineReceived;
            _lastUsedTime = incomingSendTime;
            bool respawned = syncRespawnGeneration != respawnGeneration;
            health = syncHealth;
            respawnGeneration = syncRespawnGeneration;
            resetApplied = syncResetApplied;
            resetApplying = resetApplied;
            hitPlayers = new int[players];
            hitNumbers = new int[numbers];
            for (int index = 0; index < players; index++)
            {
                hitPlayers[index] = syncHitPlayers[index];
                hitNumbers[index] = syncHitNumbers[index];
            }

            _NotifyChanged(respawned);
        }

        // ---- 計算（EditMode で確かめる） ----

        /// <summary>
        /// 命中の申告を使うか（仕様書 0.6.0 の 1.2 の 1〜7）。1 つでも外れたら使わない。返すのは HitUse か、外れた理由。
        /// 重複は、撃った車両ごとに覚えた命中と比べ、同じ人で番号が以下なら重複。別の人（所有権が移った）は番号が小さくても重複でない。
        /// </summary>
        public static int ClassifyHit(bool owner, bool senderIsShooterOwner, int shooterIndex, int ownIndex, int vehicleCount, int hitGeneration, int generation,
            int health, int senderId, int fireNumber, int lastPlayer, int lastNumber)
        {
            if (!owner)
            {
                return HitNotOwner;
            }

            if (shooterIndex < 0 || shooterIndex >= vehicleCount || shooterIndex == ownIndex)
            {
                return HitBadShooter;
            }

            if (!senderIsShooterOwner)
            {
                return HitWrongSender;
            }

            if (hitGeneration != generation)
            {
                return HitOldGeneration;
            }

            if (health <= 0)
            {
                return HitDestroyed;
            }

            if (fireNumber < 0)
            {
                return HitBadNumber;
            }

            if (senderId == lastPlayer && fireNumber <= lastNumber)
            {
                return HitDuplicate;
            }

            return HitUse;
        }

        /// <summary>HP からダメージ（四捨五入。負は 0）を引く。0 で止まる。</summary>
        public static int ApplyDamage(int health, float damage)
        {
            return Mathf.Max(0, health - Mathf.Max(0, Mathf.RoundToInt(damage)));
        }

        /// <summary>最大 HP の設定（小数）を、送る整数にする。1 より小さければ 1。</summary>
        public static int MaxHealthPoints(float maxHealth)
        {
            return Mathf.Max(1, Mathf.RoundToInt(maxHealth));
        }

        public static bool IsRespawnDue(float timer, float delay)
        {
            return timer >= delay;
        }

        /// <summary>HP のバーの長さ（最大に対する割合、0〜1）。</summary>
        public static float FillRatio(int health, int maxPoints)
        {
            return maxPoints > 0 ? Mathf.Clamp01((float)health / maxPoints) : 0f;
        }

        /// <summary>
        /// 受けた生存の状態を使うか。形式・HP の範囲（0〜最大）・世代が負でない・2 つの配列の長さがそろってシーンの車両の数と同じ・
        /// 適用済みの番号（形式と一組で見る。<see cref="YakimaTankResetController.IsAppliedValid"/>）・送った時刻が新しい。
        /// expectedLength が UnknownCount なら、シーンの車両の数とは比べない。長さが負は配列がない。
        /// </summary>
        public static bool IsValidState(byte format, int health, int maxHealth, int generation, int playersLength, int numbersLength, int expectedLength,
            int resetApplied, int acceptedResetApplied, float sendTime, float lastUsedTime)
        {
            return format == SyncFormat
                   && YakimaTankResetController.IsAppliedValid(resetApplied, acceptedResetApplied)
                   && health >= 0 && health <= maxHealth
                   && generation >= 0
                   && playersLength >= 0 && playersLength == numbersLength
                   && (expectedLength == UnknownCount || playersLength == expectedLength)
                   && YakimaTankResetController.IsSendTimeValid(sendTime, lastUsedTime);
        }
    }
}
