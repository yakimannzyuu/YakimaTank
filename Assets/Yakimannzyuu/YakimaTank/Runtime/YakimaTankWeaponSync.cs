using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 武器の同期（仕様書 0.5.0）。ルートの子の `Weapon` に置き、車体とは別の所有権の領域にする（将来、武器だけを砲手に渡せる）。
    /// オーナーは、座っている人の入力か、空席で資格のある Bot の要求（<see cref="YakimaTankBotDriver"/>）から砲塔と砲身を回し、装填して撃ち、角度・装填・発射の番号と砲口・全車両リセットの適用済みの番号（#7）を送る。オーナー以外は最新の角度へ寄せ、
    /// 発射の番号が変わったら見た目の砲弾を出す。命中を数えるのは撃った人のクライアントの砲弾だけで、当たった車両の生存の状態へ申告する（0.6.0）。
    /// 全体リセット（#7）では、オーナーが自分の R で角度・装填を 1 回だけ戻し、各端末が境界の前の R の砲弾を止める（D2-A）。
    /// 計算は静的な関数に分けて EditMode で確かめる。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class YakimaTankWeaponSync : UdonSharpBehaviour
    {
        /// <summary>2 は #7 の適用済みの番号（syncResetApplied）を足した形式。</summary>
        public const byte SyncFormat = 2;
        public const int NoVehicle = -1;

        /// <summary>受けた上下の角度の範囲の確かめで許す幅（度）。設定を Play 中に直した直後の丸めを弾かないため。</summary>
        public const float AngleTolerance = 0.5f;

        /// <summary>角度がこれより変わったら、送る間隔ごとに送る（度）。</summary>
        public const float SendAngle = 0.05f;

        [Header("砲塔・武器（Play 中に再適用できる）")]
        [Tooltip("砲塔の回る速さ（度/秒）")]
        public float turretTurnRate = 30f;

        [Tooltip("砲身の回る速さ（度/秒）")]
        public float gunTurnRate = 15f;

        [Tooltip("砲身の上下の下限（度、上が正）")]
        public float gunPitchMin = -10f;

        [Tooltip("砲身の上下の上限（度、上が正）")]
        public float gunPitchMax = 20f;

        [Tooltip("弾速（m/s）")]
        public float shellSpeed = 200f;

        [Tooltip("砲弾に掛かる重力（m/s²）")]
        public float shellGravity = 9.81f;

        [Tooltip("砲弾の寿命（秒）")]
        public float shellLifetime = 3f;

        [Tooltip("装填の時間（秒）")]
        public float reloadTime = 3f;

        [Tooltip("1 発のダメージ。当たった車両のオーナーが、撃った車両のこの値で HP を引く")]
        public float damage = 25f;

        [Header("生成で決まる値")]
        public YakimaTankVehicleSync vehicleSync;
        public YakimaTankSeat seat;
        public YakimaTankControlState control;

        /// <summary>自分の車両の生存の状態。破壊の間は撃たない。復活で自分の領域を戻す。</summary>
        public YakimaTankLife life;

        /// <summary>自分の車両の演出の Udon。発砲の表示を渡す先（#15 の S4）。砲弾も、着弾の表示をここへ渡す（S5）。生成が入れる。</summary>
        public YakimaTankVehicleEffects effects;
        public Transform turret;
        public Transform barrel;

        /// <summary>砲口。前が撃つ向き。</summary>
        public Transform muzzle;

        /// <summary>砲塔の左右の軸（砲塔の親から見た、車体の上の向き）と最初の向き。モデルの軸を生成で解く。</summary>
        public Vector3 turretAxis = Vector3.up;
        public Quaternion turretBaseRotation = Quaternion.identity;

        /// <summary>砲身の上下の軸（砲身の親から見た、車体の右の向き）と最初の向き。</summary>
        public Vector3 barrelAxis = Vector3.right;
        public Quaternion barrelBaseRotation = Quaternion.identity;

        public YakimaTankShell[] shells = new YakimaTankShell[0];

        /// <summary>砲弾の光線のレイヤー。車両の物理の形（Walkthrough）とプレイヤーを除く。</summary>
        public int shellMask = -1;

        [Header("同期変数")]
        [UdonSynced] public byte syncFormat = SyncFormat;
        [UdonSynced] public float syncYaw;
        [UdonSynced] public float syncPitch;
        [UdonSynced] public bool syncLoaded = true;
        [UdonSynced] public int syncFireNumber;
        [UdonSynced] public Vector3 syncFirePosition;
        [UdonSynced] public Vector3 syncFireDirection;

        /// <summary>この領域が最後に適用した全体の要求番号（#7 の R）。角度・装填と同じ送信で送る。既定値の -1 は、オーナーが一度も送っていない。</summary>
        [UdonSynced] public int syncResetApplied = YakimaTankResetController.Unknown;

        /// <summary>受けた状態の送った時刻（受ける側の Time.realtimeSinceStartup の軸）。OnDeserialization が入れる。</summary>
        public float incomingSendTime;

        /// <summary>最後に送れた状態の大きさ（バイト。VRChat が知らせる値）。デバッグ UI が出す。</summary>
        public int lastSentBytes;

        [Header("状態（実行中に変わる）")]
        public bool isOwnerMode;
        public float yaw;
        public float pitch;
        public bool loaded = true;
        public float reloadTimer;
        public int fireNumber;
        public Vector3 firePosition;
        public Vector3 fireDirection;

        /// <summary>自分がこの武器で前に撃った最後の番号。所有権が移っても覚えておく（1.2 の命中の見分け方）。</summary>
        public int lastOwnFire;

        /// <summary>VR の入力（量で回す）か、Desktop の入力（目標の角度へ向く）か。座席が乗ったときに決める。</summary>
        public bool aimByRate;

        public int requestedCount;
        public int rejectedCount;

        /// <summary>受けた状態から出した見た目の砲弾の数（テストと確かめ用）。</summary>
        public int shownFires;

        /// <summary>撃った人のクライアントで、自分の砲弾が当たった車両の番号と、当たった数と、送った命中の申告の数。</summary>
        public int lastHitVehicle = NoVehicle;
        public int hitCount;
        public int sentHits;

        /// <summary>当たったが、全体リセットの境界をまたいだので申告しなかった数（<see cref="YakimaTankResetController.ShouldReportHit"/>。テストと確かめ用）。</summary>
        public int droppedHits;

        /// <summary>オーナーが角度・装填を初期値に戻した数（通常の復活と全体リセット。テストと確かめ用）。</summary>
        public int rearms;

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
        private bool _retrySend;
        private bool _hasState;
        private float _lastUsedTime = float.NegativeInfinity;
        private float _targetYaw;
        private float _targetPitch;
        private bool _pendingSend;
        private float _lastRequestTime = float.NegativeInfinity;
        private float _sentYaw;
        private float _sentPitch;
        private int _nextShell;

        /// <summary>復活の通知で最後に見た、自分の車両の Life の適用済みの番号。進んだ通知は手動リセットによる世代の変化とみなす。</summary>
        private int _lifeResetSeen = YakimaTankResetController.Unknown;

        // Start の前に届いた状態（仕様書 0.6.2 の 1.4）。印と、送った時刻が最新の有効な 1 つ。
        private bool _earlyReceived;
        private float _earlyTime = float.NegativeInfinity;
        private float _earlyYaw;
        private float _earlyPitch;
        private bool _earlyLoaded;
        private int _earlyFireNumber;
        private Vector3 _earlyFirePosition;
        private Vector3 _earlyFireDirection;
        private int _earlyResetApplied = YakimaTankResetController.Unknown;

        private void Start()
        {
            _started = true;
            if (_IsLocalOwner())
            {
                isOwnerMode = true;
                _pendingSend = true;
                if (_earlyReceived)
                {
                    rejectedCount++;
                }

                _earlyReceived = false;
                _TakeResetBaseline(false);
            }
            else if (_earlyReceived)
            {
                _AcceptState();
            }

            _ApplyAngles();
            _CheckReset();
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
                    _BecomeOwner();
                }
            }
            else if (isOwnerMode)
            {
                _BecomeRemote();
            }

            if (Utilities.IsValid(seat))
            {
                seat._OnOwnerChanged();
            }
        }

        /// <summary>
        /// 所有権を受け取ったら、受けた状態から続ける。装填中なら最初から数え直し、装填済みならそのまま（残り時間は同期しない）。
        /// 発射の番号は、撃つときに受けた番号と自分の最後の番号の大きい方から続ける。
        /// </summary>
        private void _BecomeOwner()
        {
            isOwnerMode = true;
            reloadTimer = 0f;
            _pendingSend = true;
            _TakeResetBaseline(true);
            _CheckReset();
        }

        /// <summary>所有権を失ったら、飛んでいる自分の砲弾は命中を数えずに消す。角度は今の見た目から寄せ始める。始めたリセットの適用は新しいオーナーに任せる。</summary>
        private void _BecomeRemote()
        {
            isOwnerMode = false;
            _pendingSend = false;
            _retrySend = false;
            resetApplying = resetApplied;
            _targetYaw = yaw;
            _targetPitch = pitch;
            for (int index = 0; index < shells.Length; index++)
            {
                YakimaTankShell shell = shells[index];
                if (Utilities.IsValid(shell) && shell.counting)
                {
                    shell._Stop();
                }
            }
        }

        /// <summary>
        /// オーナーになったときの適用済みの番号。受けた状態があればその番号を角度・装填と一組で引き継ぐ。受けずにオーナーになった（初代のオーナーと、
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

        /// <summary>
        /// 受付が、この端末が知った R を知らせる。オーナーでなくても覚えておき、オーナーになったときに適用する。
        /// 新しい R を知ったら（手動リセットの境界を受けたら）、その前の R の砲弾を止める（D2-A）。同じ R の知らせ直しでは止めない。
        /// </summary>
        public void _OnResetRequested(int requestValue)
        {
            if (requestValue > resetRequest)
            {
                resetRequest = requestValue;
                _StopShellsBefore(requestValue);
            }

            _CheckReset();
        }

        /// <summary>
        /// 前の R の砲弾（自分の数える弾も、ほかの人の発射の見た目の弾も）を止める（SPEC §6）。止めるだけで、命中の申告も着弾も出さない。
        /// 通常の復活では呼ばない（復活をまたいだ弾と相打ちは有効）。新しい R の弾（状態が R より先に届いて出した弾）は止めない。
        /// </summary>
        private void _StopShellsBefore(int requestValue)
        {
            for (int index = 0; index < shells.Length; index++)
            {
                YakimaTankShell shell = shells[index];
                if (Utilities.IsValid(shell) && shell.active && YakimaTankResetController.IsBeforeReset(shell.resetNumber, requestValue))
                {
                    shell._Stop();
                }
            }
        }

        /// <summary>
        /// 要求を照合し直す（受付の知らせ・Start・所有権の確定・送れなかったときに呼ぶ）。適用の直前にも実際のオーナーかを確かめる。
        /// 初期化の本体は通常の復活と共用する（<see cref="_Rearm"/>：左右 0・上下は 0 を動ける範囲に収めた角度・装填済み・装填の時間 0）。
        /// 加えて前の発射の位置と向きを 0 にし、新しい R の最初の状態で、前の発射を受け損ねた人の画面に前の発射を出させない（SPEC §6）。
        /// 発射の番号と自分の最後の番号は残す。初期化は失敗しないので、同じ呼出しの中で適用済みにして、角度・装填と同じ送信で送る。
        /// 手動リセットの武器の初期化はここだけで行い、Life の世代の通知（_OnRespawned）では戻さない（二重の再装填・再照準を避ける）。
        /// </summary>
        public void _CheckReset()
        {
            if (!YakimaTankResetController.ShouldStartReset(_started, isOwnerMode && _IsLocalOwner(), resetRequest, resetApplied, resetApplying))
            {
                return;
            }

            resetApplying = resetRequest;
            resetStarts++;
            _Rearm();
            firePosition = Vector3.zero;
            fireDirection = Vector3.zero;
            _CompleteReset();
        }

        /// <summary>初期化を終えたときに呼ぶ（_CheckReset が角度・装填を戻した直後）。始めた R を適用済みにして、角度・装填と同じ送信で送る。所有権を失っていたら書かない。</summary>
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

        /// <summary>座席から呼ぶ。VR は量で回し、Desktop は目標の角度へ向く。</summary>
        public void _SetAimByRate(bool value)
        {
            aimByRate = value;
        }

        /// <summary>
        /// 人の入力で照準を動かし、撃てるか：車体と武器の両方の所有権を持ち、自分が座って入力が有効になっていて、車両が破壊されていない。
        /// 所有権を失った通知が届く前はオーナーの印だけが残っているので、両方とも実際のオーナーかも見る。
        /// 無人の Bot は、これとは別に <see cref="_ResolveBot"/> で確かめる。
        /// </summary>
        private bool _IsArmed()
        {
            return isOwnerMode
                   && Utilities.IsValid(seat) && seat.localSeated && !seat.waitingOwnership
                   && Utilities.IsValid(vehicleSync) && vehicleSync.isOwnerMode
                   && (!Utilities.IsValid(life) || !life._IsDestroyed())
                   && _IsLocalOwner() && YakimaTankVehicle.IsLocallyOwned(vehicleSync.gameObject);
        }

        /// <summary>この車両を狙わせてよい Bot の部品。資格か目標がなければ null。空席・所有権・HP・設定・リセットは、部品が今の状態で確かめ直す。</summary>
        private YakimaTankBotDriver _ResolveBot()
        {
            if (!Utilities.IsValid(vehicleSync) || !Utilities.IsValid(vehicleSync.vehicle))
            {
                return null;
            }

            YakimaTankBotDriver bot = vehicleSync.vehicle.botDriver;
            return Utilities.IsValid(bot) && bot._CanAim() ? bot : null;
        }

        /// <summary>
        /// 生存の状態が、復活の世代が変わったのを見て呼ぶ。武器のオーナーなら、自分の領域（角度・装填）を初期値に戻して送る。
        /// ほかの人の画面は、武器の同期で戻る。飛んでいる自分の砲弾は残す（相打ちがある）。
        /// 世代の変化に手動リセットが入っている（Life の適用済みの番号が進んだ）ときは戻さない。武器は自分の R で 1 回だけ戻すので、
        /// 武器が先に戻して撃ち直した後に Life の通知が届いても、新しい照準・装填を戻さない（SPEC §4 の④。Life が先に届いたら、武器は R を受けたときに戻す）。
        /// </summary>
        public void _OnRespawned()
        {
            int lifeApplied = Utilities.IsValid(life) ? life.resetApplied : YakimaTankResetController.Unknown;
            bool manual = YakimaTankResetController.IsManualRenewal(lifeApplied, _lifeResetSeen);
            if (lifeApplied > _lifeResetSeen)
            {
                _lifeResetSeen = lifeApplied;
            }

            if (!isOwnerMode || manual)
            {
                return;
            }

            _Rearm();
        }

        /// <summary>通常の復活と全体リセット（#7）が共用する武器の初期化の本体。角度・装填を初期値に戻し、すぐに送る。</summary>
        private void _Rearm()
        {
            yaw = 0f;
            pitch = Mathf.Clamp(0f, gunPitchMin, gunPitchMax);
            loaded = true;
            reloadTimer = 0f;
            rearms++;
            _pendingSend = true;
            _ApplyAngles();
        }

        private void Update()
        {
            if (!_started)
            {
                return;
            }

            float deltaTime = Time.deltaTime;
            if (isOwnerMode)
            {
                _UpdateOwner(deltaTime);
            }
            else
            {
                yaw = StepYawToTarget(yaw, _targetYaw, turretTurnRate, deltaTime);
                pitch = StepPitchToTarget(pitch, _targetPitch, gunTurnRate, deltaTime, gunPitchMin, gunPitchMax);
            }

            _ApplyAngles();
        }

        private void _UpdateOwner(float deltaTime)
        {
            bool armed = _IsArmed();
            bool hasControl = Utilities.IsValid(control);

            // 人が優先。Bot の角度も、Desktop の人の照準と同じ速さと範囲で追う。
            YakimaTankBotDriver bot = armed ? null : _ResolveBot();
            bool hasBot = Utilities.IsValid(bot);
            if (hasBot)
            {
                yaw = StepYawToTarget(yaw, YakimaTankVehicle.FiniteOrZero(bot.aimYawRequest), turretTurnRate, deltaTime);
                pitch = StepPitchToTarget(pitch, YakimaTankVehicle.FiniteOrZero(bot.aimPitchRequest), gunTurnRate, deltaTime, gunPitchMin, gunPitchMax);
            }
            else if (armed && hasControl)
            {
                // 有限でない値が一度でも角度に入ると、その後の正しい入力でも戻らない。
                float yawInput = YakimaTankVehicle.FiniteOrZero(control.turretYawInput);
                float pitchInput = YakimaTankVehicle.FiniteOrZero(control.gunPitchInput);
                if (aimByRate)
                {
                    yaw = StepYawByRate(yaw, yawInput, turretTurnRate, deltaTime);
                    pitch = StepPitchByRate(pitch, pitchInput, gunTurnRate, deltaTime, gunPitchMin, gunPitchMax);
                }
                else
                {
                    yaw = StepYawToTarget(yaw, yawInput * YakimaTankDesktopInput.MaxViewYaw, turretTurnRate, deltaTime);
                    pitch = StepPitchToTarget(pitch, pitchInput * YakimaTankDesktopInput.MaxViewPitch, gunTurnRate, deltaTime, gunPitchMin, gunPitchMax);
                }
            }

            if (!loaded)
            {
                reloadTimer += deltaTime;
                if (IsReloaded(reloadTimer, reloadTime))
                {
                    loaded = true;
                    _pendingSend = true;
                }
            }

            // 撃つ直前に、資格をもう一度確かめる。撃つと命中の申告まで進み、取り消せない。
            if (hasControl && ShouldFire(loaded, control.fire, armed) && _IsArmed())
            {
                // その回の角度を当ててから砲口を読む。当てる前だと、1 フレーム前の向きと位置で撃つ。
                _ApplyAngles();
                _Fire();
            }
            else if (hasBot && ShouldFire(loaded, bot.fireRequest, true))
            {
                _ApplyAngles();
                if (bot._ConfirmShot())
                {
                    _Fire();
                    bot._OnShotFired();
                }
            }

            float now = Time.realtimeSinceStartup;
            float interval = Utilities.IsValid(vehicleSync) ? vehicleSync.sendInterval : 0.1f;
            bool turned = Mathf.Abs(Mathf.DeltaAngle(yaw, _sentYaw)) > SendAngle || Mathf.Abs(pitch - _sentPitch) > SendAngle;

            // 所有権を失った通知が届く前は、オーナーの印だけが残っている。
            if ((_pendingSend || ((turned || _retrySend) && now - _lastRequestTime >= interval)) && _IsLocalOwner())
            {
                _pendingSend = false;
                _retrySend = false;
                _lastRequestTime = now;
                _sentYaw = yaw;
                _sentPitch = pitch;
                requestedCount++;
                RequestSerialization();
            }
        }

        private void _Fire()
        {
            fireNumber = NextFireNumber(fireNumber, lastOwnFire);
            lastOwnFire = fireNumber;
            loaded = false;
            reloadTimer = 0f;
            Transform from = Utilities.IsValid(muzzle) ? muzzle : transform;
            firePosition = from.position;
            fireDirection = from.forward;
            _LaunchShell(firePosition, fireDirection, true, fireNumber, resetApplied);
            _pendingSend = true;
        }

        /// <summary>砲弾を出す。reset は発射元の適用済みの R（自分の発射は自分の番号、ほかの人の発射は受けた状態の番号）。</summary>
        private void _LaunchShell(Vector3 position, Vector3 direction, bool counting, int number, int reset)
        {
            if (shells.Length == 0)
            {
                return;
            }

            // 空いている砲弾を順に探す。空きがなければ（Play 中に装填の時間を短くしたときなど）、一番前に撃った砲弾を使い回す。
            int chosen = _nextShell;
            for (int offset = 0; offset < shells.Length; offset++)
            {
                int index = (_nextShell + offset) % shells.Length;
                if (Utilities.IsValid(shells[index]) && !shells[index].active)
                {
                    chosen = index;
                    break;
                }
            }

            _nextShell = (chosen + 1) % shells.Length;
            YakimaTankShell shell = shells[chosen];
            if (Utilities.IsValid(shell))
            {
                shell._Launch(position, direction * shellSpeed, counting, number, reset);

                // 発砲の表示は、砲弾を起動したこの枝からだけ出す（#15 SPEC 1.3）。入力・送信・装填の開始や、起動できなかった発射からは出さない。
                // 受けた発射も同じ位置と向きで出す。観戦側で寄せている途中の砲口から算出し直すと、砲弾の出た所とずれるため。
                if (Utilities.IsValid(effects))
                {
                    effects._PlayFire(position, direction);
                }
            }
        }

        /// <summary>
        /// 撃った人のクライアントの砲弾が、ほかの車両の命中用のトリガーに当たったときに呼ぶ。当たった車両の生存の状態のオーナーへ、
        /// 撃った車両の番号・発射の番号・いま見えている相手の復活の世代を申告する（仕様書 0.6.0 の 1.2）。送り直さない。
        /// shellReset は砲弾を撃ったときの R。弾の R・この端末が知る R・相手の Life の適用済みの番号がそろわなければ申告しない（#7 SPEC §6。申告の引数は変えない）。
        /// </summary>
        public void _OnShellHit(YakimaTankHitbox hitbox, int number, int shellReset)
        {
            if (!Utilities.IsValid(hitbox) || !Utilities.IsValid(hitbox.vehicle))
            {
                return;
            }

            lastHitVehicle = hitbox.vehicle.vehicleIndex;
            hitCount++;
            YakimaTankLife target = hitbox.life;
            int shooter = Utilities.IsValid(vehicleSync) ? vehicleSync.vehicleIndex : NoVehicle;
            if (!Utilities.IsValid(target) || shooter < 0)
            {
                return;
            }

            if (!YakimaTankResetController.ShouldReportHit(shellReset, resetRequest, target.resetApplied))
            {
                droppedHits++;
                return;
            }

            sentHits++;
            target.SendCustomNetworkEvent(NetworkEventTarget.Owner, nameof(YakimaTankLife.ReceiveHit), shooter, number, target.respawnGeneration);
        }

        private void _ApplyAngles()
        {
            if (Utilities.IsValid(turret))
            {
                turret.localRotation = Quaternion.AngleAxis(yaw, turretAxis) * turretBaseRotation;
            }

            if (Utilities.IsValid(barrel))
            {
                // 右の軸まわりの正の回転は前を下げるので、上を正にするために負にする。
                barrel.localRotation = Quaternion.AngleAxis(-pitch, barrelAxis) * barrelBaseRotation;
            }
        }

        public override void OnPreSerialization()
        {
            // 送る要求をした後に所有権が移っていることがあるので、送る直前にも実際のオーナーかを見る。
            if (!isOwnerMode || !_IsLocalOwner())
            {
                return;
            }

            syncFormat = SyncFormat;
            syncYaw = yaw;
            syncPitch = pitch;
            syncLoaded = loaded;
            syncFireNumber = fireNumber;
            syncFirePosition = firePosition;
            syncFireDirection = fireDirection;
            syncResetApplied = resetApplied;
        }

        /// <summary>
        /// 送れなかった状態は、送る間隔を置いて送り直す（角度・装填と組の適用済みの番号を落とさないため。毎フレームは要求しない）。そのときに要求も照合し直す。
        /// </summary>
        public override void OnPostSerialization(SerializationResult result)
        {
            if (!result.success)
            {
                _retrySend = isOwnerMode;
                _CheckReset();
                return;
            }

            lastSentBytes = result.byteCount;
        }

        public override void OnDeserialization(DeserializationResult result)
        {
            incomingSendTime = result.sendTime;
            _AcceptState();
        }

        /// <summary>
        /// 受けた状態（同期変数と incomingSendTime）を確かめて使う。オーナーでは何もしない。
        /// OnDeserialization から呼ぶ。ClientSim は別のクライアントからの受信を再現できないので、PlayMode のテストはここへ直接入れる。
        /// 送った人の保留は作らない。所有権が移る前後の表示のずれは許す（仕様書 0.5.0 の 1.2）。
        /// Start の前に届いた状態は、角度にも発射にも使わずに覚えておき、Start で角度を描く前にここを通して 1 回だけ使う（仕様書 0.6.2 の 1.4）。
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
                _earlyReceived = false;
                _UseState(SyncFormat, _earlyYaw, _earlyPitch, _earlyLoaded, _earlyFireNumber, _earlyFirePosition, _earlyFireDirection, _earlyResetApplied, _earlyTime);
                return;
            }

            _UseState(syncFormat, syncYaw, syncPitch, syncLoaded, syncFireNumber, syncFirePosition, syncFireDirection, syncResetApplied, incomingSendTime);
        }

        /// <summary>
        /// Start の前に届いた状態を、角度・装填・発射の番号・適用済みの番号・受けた時刻を進めずに覚える。確かめ方は通常の受信と同じ（IsValidState）で、
        /// 覚えた状態より送った時刻が新しく、適用済みの番号が小さくないものだけに置き換える。Start の前の途中の発射は出さない。
        /// </summary>
        private void _KeepEarlyState()
        {
            // _IsLocalOwner はローカルのプレイヤーがいないと自分をオーナーとみなす。Start の前はまだ決められないので、ここでは捨てない。
            VRCPlayerApi local = Networking.LocalPlayer;
            if (Utilities.IsValid(local) && Networking.IsOwner(local, gameObject))
            {
                return;
            }

            int accepted = _earlyReceived ? _earlyResetApplied : resetApplied;
            if (!IsValidState(syncFormat, syncYaw, syncPitch, syncFireNumber, syncFirePosition, syncFireDirection, syncResetApplied, accepted, incomingSendTime, _earlyTime,
                    gunPitchMin, gunPitchMax))
            {
                rejectedCount++;
                return;
            }

            _earlyReceived = true;
            _earlyTime = incomingSendTime;
            _earlyResetApplied = syncResetApplied;
            _earlyYaw = syncYaw;
            _earlyPitch = syncPitch;
            _earlyLoaded = syncLoaded;
            _earlyFireNumber = syncFireNumber;
            _earlyFirePosition = syncFirePosition;
            _earlyFireDirection = syncFireDirection;
        }

        private void _UseState(byte format, float stateYaw, float statePitch, bool stateLoaded, int number, Vector3 position, Vector3 direction, int applied, float sendTime)
        {
            if (!IsValidState(format, stateYaw, statePitch, number, position, direction, applied, resetApplied, sendTime, _lastUsedTime, gunPitchMin, gunPitchMax))
            {
                rejectedCount++;
                return;
            }

            bool first = !_hasState;
            _hasState = true;
            _baseline = YakimaTankResetController.BaselineReceived;
            _lastUsedTime = sendTime;
            resetApplied = applied;
            resetApplying = applied;
            _targetYaw = stateYaw;
            _targetPitch = statePitch;
            loaded = stateLoaded;

            // この端末が知る R より前の R の状態からは発射を出さない（境界の前の弾は止めたので、遅れて届いた前の発射も出さない。SPEC §6）。
            // 向きが 0 の状態（全体リセットの最初の状態）も出さない。番号は覚える。
            bool current = !YakimaTankResetController.IsBeforeReset(applied, resetRequest);
            if (current && ShouldShowFire(first, number, fireNumber) && direction.sqrMagnitude > 0.25f)
            {
                _LaunchShell(position, direction.normalized, false, number, applied);
                shownFires++;
            }

            fireNumber = number;
            if (first)
            {
                // 途中参加は、最初に受けた角度にすぐ置く。
                yaw = _targetYaw;
                pitch = Mathf.Clamp(_targetPitch, gunPitchMin, gunPitchMax);
            }
        }

        // ---- 計算（EditMode で確かめる） ----

        /// <summary>左右の角度を -180〜180 にする。</summary>
        public static float WrapAngle(float angle)
        {
            angle = Mathf.Repeat(angle + 180f, 360f) - 180f;
            return angle <= -180f ? angle + 360f : angle;
        }

        /// <summary>Desktop・オーナー以外：目標の左右の角度へ、近い向きに回る速さで向く（全周）。</summary>
        public static float StepYawToTarget(float yaw, float targetYaw, float turnRate, float deltaTime)
        {
            return WrapAngle(Mathf.MoveTowardsAngle(yaw, targetYaw, turnRate * deltaTime));
        }

        /// <summary>Desktop・オーナー以外：目標の上下の角度へ回る速さで向き、動ける範囲で止まる。</summary>
        public static float StepPitchToTarget(float pitch, float targetPitch, float turnRate, float deltaTime, float pitchMin, float pitchMax)
        {
            return Mathf.Clamp(Mathf.MoveTowards(pitch, Mathf.Clamp(targetPitch, pitchMin, pitchMax), turnRate * deltaTime), pitchMin, pitchMax);
        }

        /// <summary>VR：量（-1〜1）に回る速さを掛けて回す（全周）。</summary>
        public static float StepYawByRate(float yaw, float input, float turnRate, float deltaTime)
        {
            return WrapAngle(yaw + Mathf.Clamp(input, -1f, 1f) * turnRate * deltaTime);
        }

        /// <summary>VR：量（-1〜1）に回る速さを掛けて回し、動ける範囲で止まる。</summary>
        public static float StepPitchByRate(float pitch, float input, float turnRate, float deltaTime, float pitchMin, float pitchMax)
        {
            return Mathf.Clamp(pitch + Mathf.Clamp(input, -1f, 1f) * turnRate * deltaTime, pitchMin, pitchMax);
        }

        /// <summary>撃つか。armed は、車体と武器の両方の所有権を持ち、自分が座っているか、資格のある Bot が担当していること。押し続けても、装填ごとに 1 発。</summary>
        public static bool ShouldFire(bool loaded, bool fireInput, bool armed)
        {
            return loaded && fireInput && armed;
        }

        public static bool IsReloaded(float reloadTimer, float reloadTime)
        {
            return reloadTimer >= reloadTime;
        }

        /// <summary>
        /// 次の発射の番号。受けた番号と、自分がこの武器で前に撃った最後の番号の大きい方から続ける（仕様書 0.5.0 の 1.2）。
        /// 同じ人の番号は必ず増えるので、「撃った人のプレイヤー ID と番号」の組は重ならない。古い番号から引き継いでも、前のオーナーとはプレイヤー ID が違う。
        /// </summary>
        public static int NextFireNumber(int received, int ownLast)
        {
            return Mathf.Max(received, ownLast) + 1;
        }

        /// <summary>
        /// 受けた発射を表示するか。最初に受けた状態（途中参加）では、番号を覚えるだけ。
        /// 「大きいとき」ではなく「違うとき」にする。所有権が移ると、新しいオーナーの番号が覚えている番号より小さいことがあるため（時刻の新しさは受けるときに確かめる）。
        /// </summary>
        public static bool ShouldShowFire(bool first, int received, int shown)
        {
            return !first && received != shown;
        }

        /// <summary>
        /// 受けた状態を使うか（オーナー以外から届いた値は確かめてから使う）。比べ方を「範囲の内なら通す」にして、NaN と無限大を同じ所で弾く。
        /// 適用済みの番号は形式と一組で見る（<see cref="YakimaTankResetController.IsAppliedValid"/>）。
        /// </summary>
        public static bool IsValidState(byte format, float yaw, float pitch, int fireNumber, Vector3 firePosition, Vector3 fireDirection, int resetApplied,
            int acceptedResetApplied, float sendTime, float lastUsedTime, float pitchMin, float pitchMax)
        {
            return format == SyncFormat
                   && YakimaTankResetController.IsAppliedValid(resetApplied, acceptedResetApplied)
                   && Mathf.Abs(yaw) <= 180f
                   && pitch >= pitchMin - AngleTolerance && pitch <= pitchMax + AngleTolerance
                   && Mathf.Abs(firePosition.x) <= YakimaTankVehicleSync.MaxPosition
                   && Mathf.Abs(firePosition.y) <= YakimaTankVehicleSync.MaxPosition
                   && Mathf.Abs(firePosition.z) <= YakimaTankVehicleSync.MaxPosition
                   && fireDirection.magnitude <= 1f + YakimaTankVehicleSync.RotationTolerance
                   && fireNumber >= 0
                   && YakimaTankResetController.IsSendTimeValid(sendTime, lastUsedTime);
        }

        public static Vector3 ShellPosition(Vector3 position, Vector3 velocity, float gravity, float deltaTime)
        {
            return position + velocity * deltaTime + Vector3.down * (0.5f * gravity * deltaTime * deltaTime);
        }

        public static Vector3 ShellVelocity(Vector3 velocity, float gravity, float deltaTime)
        {
            return velocity + Vector3.down * (gravity * deltaTime);
        }

        /// <summary>
        /// 光線が拾った物から、止まる物を選ぶ。solids はワールドの物（トリガーでないコライダー）、targets はほかの車両の命中用のトリガー。
        /// どちらでもない物（自分の車両の中・乗車の判定・ほかのトリガー）は通り抜ける。近い方を返し、なければ -1。
        /// </summary>
        public static int ChooseHit(float[] distances, bool[] solids, bool[] targets, int count)
        {
            int best = -1;
            for (int index = 0; index < count; index++)
            {
                if ((solids[index] || targets[index]) && (best < 0 || distances[index] < distances[best]))
                {
                    best = index;
                }
            }

            return best;
        }
    }
}
