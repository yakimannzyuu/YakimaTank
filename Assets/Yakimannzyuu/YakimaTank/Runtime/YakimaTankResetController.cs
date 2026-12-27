using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 全車両リセットの受付（#7 SPEC §3、D4-B）。ワールドに 1 個置き、シーンの車両の一覧を参照する。
    /// 受付のオーナーだけが全体の要求番号 R を進めて送る。各端末は受けた R を一覧の車両の 3 領域（車体の同期・生存の状態・武器の同期）と座席へ知らせ、
    /// 各領域は自分がオーナーのときだけ適用する。完了は、各領域が状態と同じ送信で送る適用済みの番号を、端末ごとに数えて決める（完了の通知は送らない）。
    /// 端末ごとに全車の適用を見届けたら、座席へ知らせて止めていた入力を戻させる（SPEC §4 の⑤）。
    /// 開発ワールドでは、管理パネルの共通操作欄のボタンの面にこの部品を置き、ボタンの当たり判定の Interact で押す（SPEC §2）。
    /// 表示は端末ごとに、この端末が知る R と数えた台数から作る（全体への音・表示の同期はしない）。計算は静的な関数に分けて EditMode で確かめる。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class YakimaTankResetController : UdonSharpBehaviour
    {
        public const byte SyncFormat = 1;
        public const int NoPlayer = -1;

        /// <summary>番号を知らない（受付の R を受けていない・領域の状態を受けていない）。0 は「手動リセット 0 件」で、知らないこととは別。</summary>
        public const int Unknown = -1;

        /// <summary>
        /// R と適用済みの番号の上限。人が押す回数では届かない値で、壊れた値・書き換えられた大きな値で R が int の最大を越えて負に戻るのを防ぐ。
        /// 状態が R より先に届く経路があるので、受けた番号を今の R で抑えることはできない。
        /// </summary>
        public const int MaxRequest = 1000000;

        /// <summary>要求の 1 秒あたりの回数の上限。押すのは人で、送り直しは受付の所有権が移ったときと押し直したときだけ。</summary>
        public const int MaxRequestsPerSecond = 5;

        /// <summary>前の R の完了を待つ要求を確かめ直す間隔（秒）。送らずに、この端末の中だけで数え直す。</summary>
        public const float HeldRecheckInterval = 0.5f;

        /// <summary>送れなかった R を送り直すまでの間（秒）。</summary>
        public const float RetryDelay = 0.5f;

        // 要求を確かめた結果
        public const int RequestUse = 0;
        public const int RequestNotOwner = 1;
        public const int RequestWrongSender = 2;
        public const int RequestNotReady = 3;
        public const int RequestBadBase = 4;

        /// <summary>基準が今の R より古い。その基準からの R は受理済みなので、同じ押下として合流する。</summary>
        public const int RequestMerged = 5;

        /// <summary>基準が今の R より新しい。受付が最新の R を知らない（所有権が移った直後など）。</summary>
        public const int RequestAhead = 6;

        /// <summary>基準は今の R と同じだが、前の R がまだ全車で適用されていない。完了を見届けてから R を進める。</summary>
        public const int RequestHold = 7;

        /// <summary>R が上限に達していて、もう進められない。</summary>
        public const int RequestLimit = 8;

        /// <summary>表示を作り直す間隔（秒）。台数の変化は各領域の受信で起き、受付には知らせが来ないので、間を置いて数え直す。</summary>
        public const float DisplayInterval = 0.2f;

        // 表示の状態（SPEC §2）。完了を出すのは StatusDone だけ。
        public const int StatusNone = -1;
        public const int StatusReady = 0;
        public const int StatusRequested = 1;
        public const int StatusResetting = 2;
        public const int StatusDone = 3;
        public const int StatusNoVehicles = 4;
        public const int StatusMissing = 5;
        public const int StatusSyncing = 6;
        public const int StatusWaitingStates = 7;

        // 状態の基準の由来（#6 P1-1）。各領域と受付が、この端末だけの値として持つ（同期しない）。
        /// <summary>有効な状態を受けておらず、オーナーでもない。</summary>
        public const int BaselineUnknown = 0;

        /// <summary>初代のオーナーとして、初期値から始めた。</summary>
        public const int BaselineInitialOwner = 1;

        /// <summary>ほかの人の状態を受け、確かめを通って使った。</summary>
        public const int BaselineReceived = 2;

        /// <summary>確定した基準を持ったまま、所有権を受け取った。</summary>
        public const int BaselineInherited = 3;

        /// <summary>状態を受けないままオーナーになった。前のオーナーの状態と食い違い得るので、値がそろっていても確定にしない。</summary>
        public const int BaselineUnverified = 4;

        // 操作を保留する理由（_GetControlHoldReason）。領域ごとの理由が重なったら、番号の大きい方を出す。
        public const int HoldNone = 0;
        public const int HoldMissingRegistry = 1;
        public const int HoldMissingTarget = 2;
        public const int HoldUnknownRequest = 3;
        public const int HoldUnknownState = 4;
        public const int HoldResetInProgress = 5;

        /// <summary>この端末が知る R より新しい番号を適用済みの領域がある（R がまだ届いていない）。</summary>
        public const int HoldNewerRegion = 6;

        /// <summary>状態を受けないままオーナーになった領域か受付がある。待つだけでは解けない。</summary>
        public const int HoldUnverifiedOwner = 7;

        [Header("シーンの参照（開発ワールドの更新が入れる）")]
        public YakimaTankVehicleRegistry registry;

        /// <summary>この端末の状態の文字。なくても受付は動く。</summary>
        public Text statusText;

        /// <summary>押してリセットを始められるときのボタンの面（明るい）と、そうでないときの面（暗い）。</summary>
        public GameObject readyFace;

        public GameObject busyFace;

        [Header("同期変数")]
        [UdonSynced] public byte syncFormat = SyncFormat;

        /// <summary>全体の要求番号 R。オーナーが一度も送っていない既定値は Unknown で、受ける側の確かめで弾かれる。</summary>
        [UdonSynced] public int syncRequest = Unknown;

        /// <summary>最後に送れた状態の大きさ（バイト。VRChat が知らせる値）。</summary>
        public int lastSentBytes;

        /// <summary>受けた要求。ReceiveRequest が入れる。PlayMode のテストは、ここへ入れて _AcceptRequest を呼ぶ。</summary>
        public int incomingRequestPlayer = NoPlayer;
        public int incomingRequestBase = Unknown;

        [Header("状態（実行中に変わる）")]
        public bool isOwnerMode;

        /// <summary>この端末が知る R。オーナーは自分が進めた値、ほかの人は受けた値。</summary>
        public int request = Unknown;

        /// <summary>この端末で押した要求の基準（押したときに知っていた R）。R がこれより進むまで残し、受付が代わったら同じ基準で送り直す。</summary>
        public int pendingBase = Unknown;

        /// <summary>オーナーが、前の R の完了を待たせている要求の基準。同じ基準の要求は 1 つにまとめる。</summary>
        public int heldBase = Unknown;

        /// <summary>この端末が、一覧の全車の 3 領域で適用済みになったのを見届けた R。座席はこれを見て入力を戻す。0 は手動リセット 0 件。</summary>
        public int settledRequest;

        public int lastRequestResult = RequestUse;
        public int acceptedRequests;
        public int mergedRequests;
        public int heldRequests;
        public int rejectedRequests;

        /// <summary>この端末から送った要求の数（送り直しを含む）。</summary>
        public int sentRequests;

        public int requestedCount;
        public int rejectedCount;

        /// <summary>最後に出した表示。PlayMode のテストはここを見る（<see cref="_RefreshDisplay"/> を呼んでから）。</summary>
        public int displayStatus = StatusNone;

        public int displayApplied;
        public int displayTotal;

        /// <summary>この端末は、座っている人の入力を止めている（知っている R の全車の適用をまだ見届けていない。R4）。</summary>
        public bool displayInputHeld;

        private bool _started;

        // R の基準の由来（Baseline…）と、Start の前にほかの人の R か所有権の通知が届いた印。
        private int _baseline = BaselineUnknown;
        private bool _foreignBeforeStart;

        private float _nextDisplay;
        private int _sentOwner = NoPlayer;
        private bool _recheckScheduled;
        private bool _retryScheduled;

        private void Start()
        {
            _started = true;
            if (_IsLocalOwner())
            {
                _BecomeOwner(false);
            }

            _Dispatch();
            _CheckPending();
        }

        /// <summary>
        /// 今の R がまだ見届けていない R なら、この端末で全車の 3 領域が適用済みになったかを毎フレーム数え、なったら座席へ知らせる。
        /// 完了の通知は送らず、各領域が状態と同じ送信で送る番号から数える（受けた状態の通知を受付へ戻す経路は作らない）。見届けた後は比べるだけ。
        /// 表示は <see cref="DisplayInterval"/> ごとに数え直す。
        /// </summary>
        private void Update()
        {
            if (!_started)
            {
                return;
            }

            if (request > settledRequest && _IsComplete())
            {
                settledRequest = request;
                _DispatchSettled();
            }

            if (Time.time >= _nextDisplay)
            {
                _nextDisplay = Time.time + DisplayInterval;
                _RefreshDisplay();
            }
        }

        /// <summary>ボタンの面を押した（D1-A：インスタンスの誰でも押せる）。押せたかどうかは表示で示し、全体への音は出さない。</summary>
        public override void Interact()
        {
            _RequestReset();
            _RefreshDisplay();
        }

        /// <summary>
        /// この端末の表示を作り直す。押した要求が受理されるまでは「要求中」、R を受けた後は「リセット中 n/N」、全車の 3 領域が R を適用済みなら「完了 N/N」。
        /// 一覧がない・0 台・欠けた車両・初期同期中は理由を出し、完了にしない。変わらなければ書かない。
        /// </summary>
        public void _RefreshDisplay()
        {
            bool hasList = Utilities.IsValid(registry) && registry.vehicles != null;
            int total = hasList ? registry.vehicles.Length : 0;
            bool targetsReady = _TargetsReady();
            int applied = targetsReady ? _CountApplied() : 0;
            bool pending = pendingBase >= 0 && request <= pendingBase;
            int status = DisplayStatus(hasList, total, targetsReady, request, pending, applied);
            bool held = request > settledRequest;
            if (status == displayStatus && applied == displayApplied && total == displayTotal && held == displayInputHeld)
            {
                return;
            }

            displayStatus = status;
            displayApplied = applied;
            displayTotal = total;
            displayInputHeld = held;
            if (Utilities.IsValid(statusText))
            {
                statusText.text = StatusText(status, applied, total, held);
            }

            bool pressable = IsPressable(status);
            if (Utilities.IsValid(readyFace))
            {
                readyFace.SetActive(pressable);
            }

            if (Utilities.IsValid(busyFace))
            {
                busyFace.SetActive(!pressable);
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

        private int _OwnerId()
        {
            if (!Utilities.IsValid(Networking.LocalPlayer))
            {
                return NoPlayer;
            }

            VRCPlayerApi owner = Networking.GetOwner(gameObject);
            return Utilities.IsValid(owner) ? owner.playerId : NoPlayer;
        }

        private int _LocalId()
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

            if (_IsLocalOwner())
            {
                if (!isOwnerMode)
                {
                    _BecomeOwner(true);
                }
            }
            else
            {
                // 待たせていた要求は捨てる。押した人が、新しいオーナーへ同じ基準で送り直す。
                isOwnerMode = false;
                heldBase = Unknown;
            }

            _CheckPending();
        }

        /// <summary>
        /// 受付のオーナーになった。R を受けていなければ 0（初代のオーナーの初期基準）から始め、領域が公開した番号のほうが新しければ引き継ぐ。
        /// 引き継いだ R をすぐに送る（前のオーナーの送信が届かなかった人のため）。
        /// </summary>
        private void _BecomeOwner(bool takeOver)
        {
            isOwnerMode = true;
            _baseline = OwnerBaseline(_baseline, takeOver, _foreignBeforeStart || HasEarlierPlayer());
            if (request < 0)
            {
                request = 0;
            }

            if (!_Reconcile())
            {
                _RequestSend();
            }
        }

        /// <summary>
        /// オーナーだけ。どこかの領域が今の R より新しい番号を適用済みとして公開していれば、その R を引き継いで送り、残りへ配る。引き継いだら true。
        /// </summary>
        private bool _Reconcile()
        {
            int published = _MaxApplied();
            if (published <= request)
            {
                return false;
            }

            request = published;
            _RequestSend();
            _Dispatch();
            return true;
        }

        /// <summary>
        /// 押す入口（R5 のボタンが呼ぶ）。今の R を基準にして、受付のオーナーへ 1 回要求する。押せたら true。
        /// R を知らない・この端末から見て前の R が全車で完了していない・対象の一覧が欠けているときは送らない。
        /// 前に押した要求がまだ受理されていなければ、同じ基準で送り直す（受付で 1 回に合流する）。
        /// </summary>
        public bool _RequestReset()
        {
            if (!_started)
            {
                return false;
            }

            if (pendingBase >= 0 && request > pendingBase)
            {
                pendingBase = Unknown;
            }

            if (pendingBase >= 0)
            {
                _SendRequest();
                return true;
            }

            if (!_IsComplete())
            {
                return false;
            }

            pendingBase = request;
            _SendRequest();
            return true;
        }

        /// <summary>自分がオーナーなら、その場で受付の確かめを通す（自分宛てのネットワークのイベントの往復を待たない）。</summary>
        private void _SendRequest()
        {
            sentRequests++;
            _sentOwner = _OwnerId();
            if (isOwnerMode)
            {
                incomingRequestPlayer = _LocalId();
                incomingRequestBase = pendingBase;
                _AcceptRequest();
                return;
            }

            SendCustomNetworkEvent(NetworkEventTarget.Owner, nameof(ReceiveRequest), pendingBase);
        }

        /// <summary>
        /// 要求の入口（オーナー宛ての引数つきのネットワークのイベント）。押した人が見ていた R を基準として受ける。
        /// 送った人は NetworkCalling.CallingPlayer で知る（要求に入れない）。確かめは _AcceptRequest。
        /// </summary>
        [NetworkCallable(MaxRequestsPerSecond)]
        public void ReceiveRequest(int baseRequest)
        {
            VRCPlayerApi caller = NetworkCalling.CallingPlayer;
            incomingRequestPlayer = Utilities.IsValid(caller) ? caller.playerId : NoPlayer;
            incomingRequestBase = baseRequest;
            _AcceptRequest();
        }

        /// <summary>
        /// 受けた要求（incomingRequest…）を確かめる。通れば R を 1 つ進めて送り、各領域へ配る。
        /// ClientSim はオーナー宛てのイベントをいつも自分で実行し、送った人も自分になるので、PlayMode のテストはここへ直接入れる。
        /// </summary>
        public void _AcceptRequest()
        {
            bool owner = isOwnerMode && _IsLocalOwner();
            if (owner)
            {
                _Reconcile();
            }

            bool sender = incomingRequestPlayer != NoPlayer && Utilities.IsValid(VRCPlayerApi.GetPlayerById(incomingRequestPlayer));
            int result = ClassifyRequest(owner, sender, _TargetsReady(), incomingRequestBase, request, _IsComplete());
            lastRequestResult = result;
            if (result == RequestUse)
            {
                _Issue();
                return;
            }

            if (result == RequestMerged)
            {
                mergedRequests++;
                return;
            }

            if (result == RequestHold)
            {
                if (heldBase == incomingRequestBase)
                {
                    mergedRequests++;
                }
                else
                {
                    heldBase = incomingRequestBase;
                    heldRequests++;
                }

                _ScheduleRecheck();
                return;
            }

            rejectedRequests++;
        }

        /// <summary>R を 1 つ進めて送り、各領域へ配る。自分の押下ならここで受理済みにする（_CheckPending から来ることがあり、UdonSharp は再帰を許さないので呼び戻さない）。</summary>
        private void _Issue()
        {
            request++;
            heldBase = Unknown;
            acceptedRequests++;
            if (pendingBase >= 0 && request > pendingBase)
            {
                pendingBase = Unknown;
            }

            _RequestSend();
            _Dispatch();
        }

        private void _ScheduleRecheck()
        {
            if (_recheckScheduled)
            {
                return;
            }

            _recheckScheduled = true;
            SendCustomEventDelayedSeconds(nameof(_RecheckHeld), HeldRecheckInterval);
        }

        /// <summary>待たせた要求を確かめ直す。前の R が全車で完了していれば R を進め、ほかの経路で R が進んでいれば合流させる。</summary>
        public void _RecheckHeld()
        {
            _recheckScheduled = false;
            if (heldBase < 0)
            {
                return;
            }

            if (!isOwnerMode || !_IsLocalOwner())
            {
                heldBase = Unknown;
                return;
            }

            _Reconcile();
            if (heldBase < request)
            {
                heldBase = Unknown;
                mergedRequests++;
                return;
            }

            if (_IsComplete())
            {
                _Issue();
                return;
            }

            _ScheduleRecheck();
        }

        /// <summary>
        /// 押した要求の行方を確かめる（Start・R の受理・受付の所有権の確定で呼ぶ）。R が基準より進んでいれば受理済み。
        /// 受付のオーナーが送ったときから代わっていれば、届かなかったとみなして同じ基準で送り直す。
        /// </summary>
        private void _CheckPending()
        {
            if (pendingBase < 0)
            {
                return;
            }

            if (request > pendingBase)
            {
                pendingBase = Unknown;
                return;
            }

            if (_OwnerId() != _sentOwner)
            {
                _SendRequest();
            }
        }

        /// <summary>
        /// 一覧の各車両の座席と 3 領域へ、今の R を知らせる（3A-4 の通知順）。先に全車の座席へ知らせて、この端末で座っている人の入力を
        /// 全車の適用を見届けるまで止めてから（所有権を待つ乗車は取り消す）、3 領域へ知らせる。各領域は自分がオーナーのときだけ適用し、
        /// ほかは覚えて待つ。適用済みの番号の確定は各領域の初期化の後、表示の初期化は確定の後（Life の通知）で、入力を戻すのは
        /// 全車の適用を見届けた後の <see cref="_DispatchSettled"/> だけ。順序の表は構成図（architecture.md）。
        /// </summary>
        private void _Dispatch()
        {
            if (request <= 0 || !Utilities.IsValid(registry) || registry.vehicles == null)
            {
                return;
            }

            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (Utilities.IsValid(vehicleSync) && Utilities.IsValid(vehicleSync.seat))
                {
                    vehicleSync.seat._OnResetRequested(request);
                }
            }

            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (!Utilities.IsValid(vehicleSync))
                {
                    continue;
                }

                vehicleSync._OnResetRequested(request);
                if (Utilities.IsValid(vehicleSync.vehicle) && Utilities.IsValid(vehicleSync.vehicle.life))
                {
                    vehicleSync.vehicle.life._OnResetRequested(request);
                }

                if (Utilities.IsValid(vehicleSync.weapon))
                {
                    vehicleSync.weapon._OnResetRequested(request);
                }
            }
        }

        /// <summary>一覧の各車両の座席へ、この端末で全車の適用を見届けた R を知らせる。</summary>
        private void _DispatchSettled()
        {
            if (!Utilities.IsValid(registry) || registry.vehicles == null)
            {
                return;
            }

            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (Utilities.IsValid(vehicleSync) && Utilities.IsValid(vehicleSync.seat))
                {
                    vehicleSync.seat._OnResetSettled(settledRequest);
                }
            }
        }

        /// <summary>一覧があり、1 台以上で、どの車両にも 3 領域がそろっている。</summary>
        public bool _TargetsReady()
        {
            if (!Utilities.IsValid(registry) || registry.vehicles == null || registry.vehicles.Length == 0)
            {
                return false;
            }

            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (!Utilities.IsValid(vehicleSync) || !Utilities.IsValid(vehicleSync.vehicle) || !Utilities.IsValid(vehicleSync.vehicle.life)
                    || !Utilities.IsValid(vehicleSync.weapon))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>この端末から見て、今の R を 3 領域とも適用済みの車両の数。1 領域でも未適用・未知なら数えない。対象が欠けていれば 0。</summary>
        public int _CountApplied()
        {
            if (!_TargetsReady())
            {
                return 0;
            }

            int count = 0;
            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (IsVehicleApplied(request, vehicleSync.resetApplied, vehicleSync.vehicle.life.resetApplied, vehicleSync.weapon.resetApplied))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// この端末から見て、今の R が全車で完了している。R が 0 でも、状態を受けていない（番号が未知の）領域が残れば完了でない。
        /// 受付を引き継いだ直後に、R と領域の番号がそろう前の画面で次の R を出さないため（SPEC §3 の 4）。
        /// </summary>
        private bool _IsComplete()
        {
            return request >= 0 && _TargetsReady() && _CountApplied() == registry.vehicles.Length;
        }

        // ---- 操作資格と表示のための厳密な判定（#6 P1-1）。#7 の受付・復旧は、上の「以上」の照合のまま使う。
        // 読むだけで、採番・再送・初期化・所有権の取得を起こさない。settledRequest を進める処理（Update）からは呼ばない（この判定が settledRequest を読むため）。

        /// <summary>最新の R を、確定した基準から知っている。R を受けないまま受付を引き継いだオーナーでは、値があっても確定にしない。</summary>
        public bool _HasConfirmedRequest()
        {
            return _started && request >= 0 && IsBaselineConfirmed(_baseline);
        }

        /// <summary>3 領域とも基準が確定し、今の R をちょうど適用済みの車両の数。R が未確定か、対象が欠けていれば 0。</summary>
        public int _CountExactlyApplied()
        {
            if (!_HasConfirmedRequest() || !_TargetsReady())
            {
                return 0;
            }

            int count = 0;
            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (vehicleSync._IsResetAppliedExactly(request) && vehicleSync.vehicle.life._IsResetAppliedExactly(request)
                    && vehicleSync.weapon._IsResetAppliedExactly(request))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// この端末から見て、最新の R が全車で確定し、操作を認めてよい。
        /// HP 0・有人・車体と武器の所有の分割は、ここでは理由にしない（車両ごとの資格として、操作する側が別に確かめる）。
        /// </summary>
        public bool _IsAllSettledForControl()
        {
            return _GetControlHoldReason() == HoldNone;
        }

        /// <summary>操作を保留する理由（Hold…）。保留しないなら HoldNone。</summary>
        public int _GetControlHoldReason()
        {
            if (!Utilities.IsValid(registry) || registry.vehicles == null || registry.vehicles.Length == 0)
            {
                return HoldMissingRegistry;
            }

            if (!_TargetsReady())
            {
                return HoldMissingTarget;
            }

            if (!_HasConfirmedRequest())
            {
                return _started && _baseline == BaselineUnverified ? HoldUnverifiedOwner : HoldUnknownRequest;
            }

            int reason = HoldNone;
            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                YakimaTankLife life = vehicleSync.vehicle.life;
                YakimaTankWeaponSync weapon = vehicleSync.weapon;
                reason = Mathf.Max(reason, RegionHoldReason(request, vehicleSync._GetBaseline(), vehicleSync.resetApplied, vehicleSync.resetApplying));
                reason = Mathf.Max(reason, RegionHoldReason(request, life._GetBaseline(), life.resetApplied, life.resetApplying));
                reason = Mathf.Max(reason, RegionHoldReason(request, weapon._GetBaseline(), weapon.resetApplied, weapon.resetApplying));
            }

            // 領域がそろっても、この端末が見届けて座席へ知らせるまでは完了にしない。
            return reason == HoldNone && settledRequest != request ? HoldResetInProgress : reason;
        }

        /// <summary>この端末が知る、領域が適用済みとして公開した番号の最大。知らなければ Unknown。</summary>
        private int _MaxApplied()
        {
            int published = Unknown;
            if (!Utilities.IsValid(registry) || registry.vehicles == null)
            {
                return published;
            }

            for (int index = 0; index < registry.vehicles.Length; index++)
            {
                YakimaTankVehicleSync vehicleSync = registry.vehicles[index];
                if (!Utilities.IsValid(vehicleSync))
                {
                    continue;
                }

                if (vehicleSync.resetApplied > published)
                {
                    published = vehicleSync.resetApplied;
                }

                if (Utilities.IsValid(vehicleSync.vehicle) && Utilities.IsValid(vehicleSync.vehicle.life) && vehicleSync.vehicle.life.resetApplied > published)
                {
                    published = vehicleSync.vehicle.life.resetApplied;
                }

                if (Utilities.IsValid(vehicleSync.weapon) && vehicleSync.weapon.resetApplied > published)
                {
                    published = vehicleSync.weapon.resetApplied;
                }
            }

            return published;
        }

        /// <summary>所有権を失った通知が届く前は、オーナーの印だけが残っている。送らなかった R は、新しいオーナーが引き継いだときに送る。</summary>
        private void _RequestSend()
        {
            if (!isOwnerMode || !_IsLocalOwner())
            {
                return;
            }

            requestedCount++;
            RequestSerialization();
        }

        public void _RetrySend()
        {
            _retryScheduled = false;
            _RequestSend();
        }

        public override void OnPreSerialization()
        {
            // 送る要求をした後に所有権が移っていることがある。
            if (!isOwnerMode || !_IsLocalOwner())
            {
                return;
            }

            syncFormat = SyncFormat;
            syncRequest = request;
        }

        /// <summary>送れなかった R は、少し置いて送り直す（受理した押下を落とさないため）。失敗が重なっても送り直しの予約は 1 つにまとめる。</summary>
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

        public override void OnDeserialization(DeserializationResult result)
        {
            _AcceptState();
        }

        /// <summary>
        /// 受けた R（同期変数）を確かめて使う。オーナーでは何もしない。R は戻さない（受けた値より小さい R は、送った人や時刻にかかわらず使わない）。
        /// Start の前に届いても覚え、Start で各領域へ配る。PlayMode のテストはここへ直接入れる。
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
            if (!IsValidState(syncFormat, syncRequest, request))
            {
                rejectedCount++;
                return;
            }

            request = syncRequest;
            _baseline = BaselineReceived;
            if (!_started)
            {
                return;
            }

            _Dispatch();
            _CheckPending();
        }

        // ---- 計算（EditMode で確かめる） ----

        /// <summary>
        /// 受付のオーナーが要求を使うか。返すのは RequestUse か、外れた理由。確かめる順は、オーナー・送った人・対象の一覧・基準の形・基準と今の R・前の R の完了。
        /// 基準が今の R より古い要求は、その基準から進めた R に合流する（同時押し・遅れて届いた送り直しを 2 件にしない）。
        /// </summary>
        public static int ClassifyRequest(bool owner, bool validSender, bool targetsReady, int baseRequest, int current, bool complete)
        {
            if (!owner)
            {
                return RequestNotOwner;
            }

            if (!validSender)
            {
                return RequestWrongSender;
            }

            if (!targetsReady || current < 0)
            {
                return RequestNotReady;
            }

            if (baseRequest < 0)
            {
                return RequestBadBase;
            }

            if (baseRequest < current)
            {
                return RequestMerged;
            }

            if (baseRequest > current)
            {
                return RequestAhead;
            }

            if (current >= MaxRequest)
            {
                return RequestLimit;
            }

            return complete ? RequestUse : RequestHold;
        }

        /// <summary>受けた R を使うか。形式が同じ・送ったことのある値（0 以上）・上限以下・知っている R より小さくない。</summary>
        public static bool IsValidState(byte format, int received, int known)
        {
            return format == SyncFormat && received >= 0 && received <= MaxRequest && received >= known;
        }

        /// <summary>
        /// 領域の状態に載った適用済みの番号を使うか。0 以上（-1 はオーナーが一度も送っていない既定値）・上限以下で、受理済みの番号より小さくない。
        /// 受理済みより古い番号の状態は、送った時刻が新しくても、送った人が新しいオーナーでも、新しい結果へ戻さない。
        /// </summary>
        public static bool IsAppliedValid(int applied, int accepted)
        {
            return applied >= 0 && applied <= MaxRequest && applied >= accepted;
        }

        /// <summary>
        /// 車両の 3 領域が受けた状態の送った時刻を使うか。有限で、最後に使った状態より新しい。NaN はどの比べ方でも false になる。
        /// 正の無限大は「新しい」と判定されるうえ、一度使うと以後の正しい状態がすべて古くなるので、上限でも見る。
        /// </summary>
        public static bool IsSendTimeValid(float sendTime, float lastUsedTime)
        {
            return sendTime > lastUsedTime && sendTime <= float.MaxValue;
        }

        /// <summary>
        /// 領域が要求の適用を始めるか。始まっていて、今の実際のオーナーで、適用済みの番号を知っていて（未知のままのオーナーはいない。0 から始める）、
        /// 知っている R が適用済みより新しく、同じ R の適用をまだ始めていない（初期化を 2 回呼ばない）。
        /// </summary>
        public static bool ShouldStartReset(bool started, bool owner, int request, int applied, int applying)
        {
            return started && owner && applied >= 0 && request > applied && request > applying;
        }

        /// <summary>
        /// 領域がオーナーになったときの適用済みの番号の基準（3A-4）。受けた状態の番号があればそれを引き継ぎ、未知（負）なら初期基準の 0。
        /// 基準を決めるのは各領域のオーナーになった処理だけで、世代や要求番号はここでは進めない。
        /// </summary>
        public static int ResetBaseline(int applied)
        {
            return applied < 0 ? 0 : applied;
        }

        /// <summary>
        /// 自分より先に参加した人がいるか。いれば自分は初代のオーナーではあり得ない。ローカルのプレイヤーが分からなければ、否定できないので true。
        /// 初代でないことの裏付けにだけ使い、所有権の有無はここから推定しない（所有権は Networking.IsOwner で見る）。先に参加した人が全員退出した後では見分けられない。
        /// 自分の番号が 1 かどうかでは見ない。番号の始まりが 1 でなければ、誰も初代になれないため。
        /// </summary>
        public static bool HasEarlierPlayer()
        {
            VRCPlayerApi local = Networking.LocalPlayer;
            if (!Utilities.IsValid(local))
            {
                return true;
            }

            VRCPlayerApi[] players = new VRCPlayerApi[VRCPlayerApi.GetPlayerCount()];
            VRCPlayerApi.GetPlayers(players);
            for (int index = 0; index < players.Length; index++)
            {
                if (Utilities.IsValid(players[index]) && players[index].playerId < local.playerId)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>基準の由来が、有効な状態を確立したものか。</summary>
        public static bool IsBaselineConfirmed(int baseline)
        {
            return baseline == BaselineInitialOwner || baseline == BaselineReceived || baseline == BaselineInherited;
        }

        /// <summary>
        /// オーナーになったときの基準の由来。確定した基準があれば引き継ぐ。なければ、Start で始まり、ほかの人が先にいた形跡（foreign）がないときだけ初代とし、
        /// 見分けられなければ未確認にする。所有権を失っても、確定した基準は捨てない。新しいオーナーは Life が変わるまで送らないので、捨てると確定し直せないため。
        /// </summary>
        public static int OwnerBaseline(int current, bool takeOver, bool foreign)
        {
            if (IsBaselineConfirmed(current))
            {
                return BaselineInherited;
            }

            return takeOver || foreign ? BaselineUnverified : BaselineInitialOwner;
        }

        /// <summary>1 領域が操作を保留させる理由。適用済みの番号は R と完全に一致させる（先の番号も、別の R の適用中も通さない）。</summary>
        public static int RegionHoldReason(int request, int baseline, int applied, int applying)
        {
            if (baseline == BaselineUnverified)
            {
                return HoldUnverifiedOwner;
            }

            if (!IsBaselineConfirmed(baseline))
            {
                return HoldUnknownState;
            }

            if (applied > request)
            {
                return HoldNewerRegion;
            }

            return applied != request || applying != applied ? HoldResetInProgress : HoldNone;
        }

        /// <summary>1 領域が、確定した基準で R をちょうど適用済みか。R が未知（負）なら false。</summary>
        public static bool IsRegionSettled(int request, int baseline, int applied, int applying)
        {
            return request >= 0 && RegionHoldReason(request, baseline, applied, applying) == HoldNone;
        }

        /// <summary>
        /// 領域の初期化を終えた後の適用済みの番号（3A-4）。今の実際のオーナーで、始めた R が適用済みより新しいときだけ始めた R に進め、
        /// それ以外は変えない。進めたかどうかは返り値と元の番号の比較で分かる（送るのは進めたときだけ）。
        /// </summary>
        public static int CompletedResetApplied(bool ownerMode, bool localOwner, int applying, int applied)
        {
            return ownerMode && localOwner && applying > applied ? applying : applied;
        }

        /// <summary>1 台の 3 領域が、どれも R を適用済み。R を知らなければ数えない。未知（-1）の領域は、R が 0 でも適用済みにしない。</summary>
        public static bool IsVehicleApplied(int value, int vehicleApplied, int lifeApplied, int weaponApplied)
        {
            return value >= 0 && vehicleApplied >= value && lifeApplied >= value && weaponApplied >= value;
        }

        /// <summary>
        /// 番号（砲弾が撃たれたときの R・受けた武器の状態の適用済みの番号）が、この端末が知る R より前の R に属する（D2-A）。
        /// 前の R の砲弾は手動リセットの境界で止め、前の R の武器の状態からは発射を出さない（SPEC §6）。
        /// </summary>
        public static bool IsBeforeReset(int number, int request)
        {
            return number < request;
        }

        /// <summary>
        /// 撃った人のクライアントが、自分の砲弾の命中を申告するか（SPEC §6）。弾の R・この端末が知る R・相手の Life の適用済みの番号がそろうときだけ申告する。
        /// 相手の新しい Life が先に届いていれば、前の R の弾を新しい世代宛てに申告しない。相手の Life を一度も受けていない（未知）なら初期基準の 0 とみなし、
        /// R が 0 の間は #7 の前と同じく申告する（相手の世代が違えば、受ける側が前の世代宛てとして捨てる）。
        /// </summary>
        public static bool ShouldReportHit(int shellReset, int request, int targetApplied)
        {
            return shellReset == request && Mathf.Max(targetApplied, 0) == shellReset;
        }

        /// <summary>
        /// Life の復活の世代の変化に、手動リセットが入っているか。Life の適用済みの番号が、前の通知で見た値（未知は初期基準の 0）より進んだ。
        /// 手動リセットの武器の初期化は武器の領域が自分の R で 1 回だけ行うので、この通知では戻さない（二重の再装填・再照準を避ける。SPEC §4 の④）。
        /// </summary>
        public static bool IsManualRenewal(int lifeApplied, int seen)
        {
            return lifeApplied > Mathf.Max(seen, 0);
        }

        /// <summary>
        /// この端末の表示の状態（SPEC §2）。理由（一覧がない・0 台・欠けた車両・R を知らない）を先に見る。次に、この端末で押して受理を待つ要求。
        /// 完了は、R が 1 以上で一覧の全車（1 台以上）が R を適用済みのときだけ。R が 0 で全車がそろえば、まだリセットしていない「押せる」。
        /// </summary>
        public static int DisplayStatus(bool hasList, int total, bool targetsReady, int request, bool pending, int applied)
        {
            if (!hasList || total <= 0)
            {
                return StatusNoVehicles;
            }

            if (!targetsReady)
            {
                return StatusMissing;
            }

            if (request < 0)
            {
                return StatusSyncing;
            }

            if (pending)
            {
                return StatusRequested;
            }

            if (applied >= total)
            {
                return request > 0 ? StatusDone : StatusReady;
            }

            return request > 0 ? StatusResetting : StatusWaitingStates;
        }

        /// <summary>押せばリセットを始められる状態（ボタンの面を明るくする）。ほかの状態でも押せるが、送らないか、待っている要求の送り直しになる。</summary>
        public static bool IsPressable(int status)
        {
            return status == StatusReady || status == StatusDone;
        }

        /// <summary>
        /// 表示の文字。1 行目が状態と台数、2 行目が理由、入力を止めている間はその理由、最後の行が押せる人（D1-A）。
        /// 同じパネルの Bot の行と表示の言語をそろえて日本語にする。文字の形は、パネルの生成で渡すフォントに任せる。
        /// </summary>
        public static string StatusText(int status, int applied, int total, bool inputHeld)
        {
            string head;
            string reason;
            switch (status)
            {
                case StatusReady:
                    head = "リセットできます";
                    reason = "押すと、全車両を開始位置へ戻します。";
                    break;
                case StatusRequested:
                    head = "要求中";
                    reason = "受付の返事を待っています。もう一度押すと送り直します。";
                    break;
                case StatusResetting:
                    head = "リセット中 " + applied.ToString() + "/" + total.ToString();
                    reason = "リセットが済んだ車両を数えています。";
                    break;
                case StatusDone:
                    head = "リセット完了 " + total.ToString() + "/" + total.ToString();
                    reason = "全車両が開始位置に戻りました。";
                    break;
                case StatusNoVehicles:
                    head = "車両なし";
                    reason = "車両の一覧が空です。ワールドを更新してください。";
                    break;
                case StatusMissing:
                    head = "車両の欠け";
                    reason = "一覧の車両が見つかりません。ワールドを更新してください。";
                    break;
                case StatusSyncing:
                    head = "同期待ち";
                    reason = "受付からリセットの番号が届くのを待っています。";
                    break;
                case StatusWaitingStates:
                    head = "同期待ち " + applied.ToString() + "/" + total.ToString();
                    reason = "車両の状態が届くのを待っています。";
                    break;
                default:
                    head = "";
                    reason = "";
                    break;
            }

            string text = "<size=80>" + head + "</size>\n" + reason;
            if (inputHeld)
            {
                text += "\n全車両のリセットが済むまで、乗車中の操作を止めています。";
            }

            return text + "\n誰でも押せます。";
        }
    }
}
