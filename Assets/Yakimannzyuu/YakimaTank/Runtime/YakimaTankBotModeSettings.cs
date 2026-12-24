using UdonSharp;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 車両ごとの Bot のモードの正本と、変更の受付（#6 SPEC §3、D2-A・D3-A・D5-A）。ワールドに 1 個置き、全車両リセットの受付（<see cref="resetController"/>）と
    /// その一覧を参照する。モードを決めて配るだけで、車両の運転・照準・射撃・所有権には触れない。
    /// 同期するのは、一覧と同じ順・長さの整数の配列 1 本だけ。1 行は「改訂番号×4＋モード」。改訂は、同じモードに戻った後に届いた古い押下を見分けるために付ける。
    /// 変更は参加者の誰でも要求でき、この部品のオーナーだけが受理して改訂を進める。押すための所有権の移動はしない。
    /// 保証するのは公開（送信の成功）まで済んだ設定。受理しただけで公開の前にオーナーが退出した変更は、どこにも残らないので復元できない。
    /// 管理パネルの行（<see cref="rows"/>）があれば、その表示の更新もここから始める。
    /// 計算は静的な関数に分けて EditMode で確かめる。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class YakimaTankBotModeSettings : UdonSharpBehaviour
    {
        public const int ModeNone = 0;
        public const int ModeMove = 1;
        public const int ModeAttack = 2;

        /// <summary>予約値。送られてきても使わない。</summary>
        public const int ModeReserved = 3;

        public const int ModeCount = 4;

        /// <summary>改訂の上限（下位 2 ビットを除いた 29 ビット）。達した行は変更を断る。0 へ戻すと、古い押下や配列が新しく見えるため。</summary>
        public const int MaxRevision = 536870911;

        /// <summary>確定した値を知らない。</summary>
        public const int Unknown = -1;

        /// <summary>
        /// 公開していない行に入れておく値。0 で埋めると「改訂 0 のなし」として正しい配列に見え、受けた人が未公開の既定値を確定にしてしまう。
        /// </summary>
        public const int Unpublished = -1;

        public const int NoPlayer = -1;

        /// <summary>押下の結果を待つ時間（秒）。過ぎたら未確認にして、押し直せるようにする。自動では送り直さない。</summary>
        public const float PendingTimeout = 3f;

        /// <summary>送れなかった設定を送り直すまでの間（秒）。</summary>
        public const float RetryDelay = 0.5f;

        /// <summary>ネットワークの初期化を待つ間に、確かめ直す間隔（秒）。</summary>
        public const float InitializeInterval = 0.5f;

        /// <summary>要求の 1 秒あたりの回数の上限。押すのは人で、同じ行は結果が決まるまで押せないので、6 行を続けて押しても届かない値にする。</summary>
        public const int MaxRequestsPerSecond = 10;

        // 設定の状態（_GetSettingsState）。使ってよいのは StateConfirmed だけ。
        public const int StateUninitialized = 0;

        /// <summary>有効な設定をまだ受けていない。</summary>
        public const int StateWaitingSync = 1;

        /// <summary>初代のオーナーとして全車「なし」を決め、最初の公開の成功を待っている。</summary>
        public const int StateWaitingPublish = 2;

        public const int StateConfirmed = 3;

        /// <summary>引継ぎか、受けた設定の食い違いを確かめられない。有効な設定を受けるまで変更を受け付けない。</summary>
        public const int StateHandover = 4;

        /// <summary>参照が欠けているか、一覧の台数と設定の行の数が合わない。</summary>
        public const int StateMisconfigured = 5;

        // 要求を確かめた結果。番号の順に確かめる。
        public const int RequestUse = 0;
        public const int RequestNotOwner = 1;
        public const int RequestWrongSender = 2;
        public const int RequestNotConfirmed = 3;
        public const int RequestBadRow = 4;
        public const int RequestBadMode = 5;
        public const int RequestOtherReset = 6;
        public const int RequestResetInProgress = 7;
        public const int RequestOtherRevision = 8;

        /// <summary>希望が今の値と同じ。改訂も送信も増やさない。</summary>
        public const int RequestSame = 9;

        public const int RequestLimit = 10;

        // この端末で押した要求の行方（_GetPendingState）。
        public const int PendingNone = 0;
        public const int PendingRequested = 1;

        /// <summary>確定値が希望と同じになった。ほかの人の同じ希望でも同じ結果で、誰の要求が通ったかは区別しない。</summary>
        public const int PendingApplied = 2;

        /// <summary>確定値が、希望とは別の値に進んだ。</summary>
        public const int PendingOther = 3;

        public const int PendingUnconfirmed = 4;

        // 受けた配列と、知っている配列の関係。
        public const int EntriesInvalid = 0;
        public const int EntriesSame = 1;
        public const int EntriesNewer = 2;
        public const int EntriesStale = 3;
        public const int EntriesConflict = 4;

        // 行の変更を保留する理由（_GetHoldReason）。
        public const int HoldNone = 0;
        public const int HoldMisconfigured = 1;
        public const int HoldBadRow = 2;
        public const int HoldWaitingSync = 3;
        public const int HoldWaitingPublish = 4;
        public const int HoldHandover = 5;

        /// <summary>全車のリセットが終わっていない。細かい理由は受付の _GetControlHoldReason。</summary>
        public const int HoldReset = 6;

        public const int HoldPending = 7;
        public const int HoldRevisionLimit = 8;

        // 車両のチーム（teamIds）。
        public const int TeamA = 0;
        public const int TeamB = 1;

        /// <summary>配置枠との対応が分からない。生成の確かめで止める。</summary>
        public const int TeamUnknown = -1;

        /// <summary>パネルの表示を作り直す間隔（秒）。HP や乗り降りの変化は、ここへ知らせが来ないため。</summary>
        public const float DisplayInterval = 0.2f;

        [Header("シーンの参照")]
        [Tooltip("全車両リセットの受付。設定の行の数は、この受付の車両の一覧から決める（別々に参照すると、行の順番が食い違い得る）")]
        public YakimaTankResetController resetController;

        [Header("パネル（生成時に入れる。同期しない。なくても設定は動く）")]
        [Tooltip("行が車両を引く一覧。受付の一覧と同じ物でなければ、行は設定不備を出す")]
        public YakimaTankVehicleRegistry registry;

        // 一覧と同じ順の、配置枠の情報。
        public string[] slotNames = new string[0];
        public int[] teamIds = new int[0];
        public string[] displayNames = new string[0];

        public YakimaTankBotPanelRow[] rows = new YakimaTankBotPanelRow[0];

        [Header("同期変数")]
        [UdonSynced] public int[] syncEntries = new int[0];

        [Header("状態（実行中に変わる）")]
        public bool isOwnerMode;
        public int settingsState = StateUninitialized;

        /// <summary>公開が済んだと分かっている確定値。ほかの人は受けた値、オーナーは送信に成功した値。</summary>
        public int[] acceptedEntries = new int[0];

        /// <summary>オーナーが受理した最新の値。送信が済むまでは acceptedEntries より進んでいる。</summary>
        public int[] workingEntries = new int[0];

        /// <summary>送信中の値。送信中に受理した変更と区別する。</summary>
        public int[] sendingEntries = new int[0];

        // この端末で押した要求（行ごと）。同期しない。
        public int[] pendingStates = new int[0];
        public int[] pendingModes = new int[0];
        public int[] pendingRevisions = new int[0];
        public int[] pendingRequests = new int[0];
        public float[] pendingTimes = new float[0];

        /// <summary>
        /// この部品の所有が変わるたびに進める、この端末だけの番号。前の所有の間に始めた送信の結果を使わないために比べる。
        /// 送信の結果には版の印がないので、所有が戻って次の送信を始めた後に届いた前の結果までは見分けられない。
        /// </summary>
        public int ownerGeneration;

        /// <summary>公開していない変更がある。</summary>
        public bool sendPending;

        /// <summary>送り直しを予約した。失敗が重なっても予約は 1 つ。</summary>
        public bool retryScheduled;

        /// <summary>最後に送れた設定の大きさ（バイト。VRChat が知らせる値）。</summary>
        public int lastSentBytes;

        public int requestedCount;
        public int sentCount;
        public int failedCount;
        public int rejectedCount;

        /// <summary>この端末から送った変更の要求の数。</summary>
        public int sentRequests;

        public int acceptedRequests;
        public int lastRequestResult = RequestUse;

        /// <summary>受けた要求。ReceiveModeRequest が入れる。PlayMode のテストは、ここへ入れて _AcceptRequest を呼ぶ。</summary>
        public int incomingPlayer = NoPlayer;
        public int incomingIndex;
        public int incomingRevision;
        public int incomingRequest;
        public int incomingMode;

        // 最後の表示の更新で数えた、全部の行に共通の値。
        public int panelState = StateUninitialized;

        /// <summary>全車の完了を認めない理由（<see cref="YakimaTankResetController"/> の Hold…）。</summary>
        public int panelResetHold;

        public int panelApplied;
        public int panelTotal;

        /// <summary>表示を作り直した数。行と文字の書き換えの数は、行とボタンが別に数える。</summary>
        public int displayRefreshes;

        private float _nextDisplay;

        private bool _started;

        /// <summary>acceptedEntries が、公開された設定を持つ。配列の中の 0 からは推測しない（全車「なし」と区別できない）。</summary>
        private bool _hasAccepted;

        // 初代のオーナーではあり得ない形跡（ほかの人の設定か所有権の通知が届いた）と、Start でオーナーだったか。
        private bool _foreign;
        private bool _ownedAtStart;

        /// <summary>確定値が最新かを確かめられない（食い違う設定を受けた・送信の結果を知る前に所有を失った）。有効な設定を受けるまで残す。</summary>
        private bool _unresolved;

        private bool _inFlight;
        private int _sendGeneration;

        // このフレームに数えた、Bot の部品に共通の判定。
        private int _botConfigFrame = -1;
        private bool _botConfigReady;
        private int _botSettledFrame = -1;
        private int _botSettledRequest;
        private bool _botSettled;

        private void Start()
        {
            _started = true;
            _ownedAtStart = _IsLocalOwner();
            _Initialize();
        }

        /// <summary>
        /// 最初の状態を決める。Start の前に受けた設定があればそれを使う。なければ、ネットワークの初期化が済むまで待ってから初代のオーナーかを決める。
        /// 待たずに決めると、遅れて届く既存の設定を全車「なし」で上書きし得るため。
        /// </summary>
        public void _Initialize()
        {
            if (!_started || (settingsState != StateUninitialized && settingsState != StateWaitingSync) || !_EnsureArrays())
            {
                return;
            }

            if (_hasAccepted)
            {
                _ApplyOwnership(_IsLocalOwner());
                return;
            }

            settingsState = StateWaitingSync;
            if (!Networking.IsNetworkSettled)
            {
                SendCustomEventDelayedSeconds(nameof(_Initialize), InitializeInterval);
                return;
            }

            if (_IsLocalOwner() && !isOwnerMode)
            {
                _ApplyOwnership(true);
            }
        }

        // ---- パネルの表示 ----

        /// <summary>パネル全体の更新の起点はここだけ。行ごとに始めると、全車の完了の判定を行の数だけ重ねる。</summary>
        private void Update()
        {
            if (rows.Length == 0 || Time.time < _nextDisplay)
            {
                return;
            }

            _nextDisplay = Time.time + DisplayInterval;
            _RefreshPanel();
        }

        /// <summary>設定か要求が変わった。続けて変わっても、次のフレームの 1 回の更新にまとめる。</summary>
        private void _QueueDisplay()
        {
            _nextDisplay = 0f;
        }

        /// <summary>全部の行に共通の値を 1 回だけ数えてから、各行を作り直す。</summary>
        public void _RefreshPanel()
        {
            displayRefreshes++;
            panelState = _GetSettingsState();
            bool confirmed = panelState == StateConfirmed;
            panelResetHold = confirmed ? resetController._GetControlHoldReason() : YakimaTankResetController.HoldNone;
            panelApplied = panelResetHold == YakimaTankResetController.HoldNone ? 0 : resetController._CountExactlyApplied();
            panelTotal = _VehicleCount();
            for (int index = 0; index < rows.Length; index++)
            {
                if (Utilities.IsValid(rows[index]))
                {
                    rows[index]._RefreshRow();
                }
            }
        }

        /// <summary>表示のための保留の理由。<see cref="_GetHoldReason"/> と同じ決め方で、全車の完了だけは最後の更新で数えた値を使う。押すときの資格には使わない。</summary>
        public int _GetPanelHoldReason(int panelIndex)
        {
            return _HoldReasonOf(panelIndex, panelState, panelResetHold == YakimaTankResetController.HoldNone);
        }

        private bool _IsLocalOwner()
        {
            VRCPlayerApi local = Networking.LocalPlayer;
            return Utilities.IsValid(local) && Networking.IsOwner(local, gameObject);
        }

        /// <summary>一覧の台数。一覧がなければ 0。Start の前にも呼ばれるので、相手の関数は呼ばずに変数だけを読む。</summary>
        private int _VehicleCount()
        {
            if (!Utilities.IsValid(resetController) || !Utilities.IsValid(resetController.registry) || resetController.registry.vehicles == null)
            {
                return 0;
            }

            return resetController.registry.vehicles.Length;
        }

        /// <summary>配列を一覧の台数でそろえる。一度そろえた後に台数が変わったら、行と車両の対応が分からないので作り直さずに false。</summary>
        private bool _EnsureArrays()
        {
            int count = _VehicleCount();
            if (count == 0)
            {
                return false;
            }

            if (acceptedEntries.Length != 0)
            {
                return acceptedEntries.Length == count;
            }

            acceptedEntries = new int[count];
            workingEntries = new int[count];
            sendingEntries = new int[count];
            pendingStates = new int[count];
            pendingModes = new int[count];
            pendingRevisions = new int[count];
            pendingRequests = new int[count];
            pendingTimes = new float[count];
            if (syncEntries == null || syncEntries.Length == 0)
            {
                _ClearSync();
            }

            return true;
        }

        private bool _ConfigReady()
        {
            int count = _VehicleCount();
            return count > 0 && acceptedEntries.Length == count && resetController._TargetsReady();
        }

        // ---- 読み取りの入口（読むだけで、送信・要求・状態の変化を起こさない） ----

        /// <summary>確定した設定を現況として使ってよい。false の間も、過去の確定値の表示は _GetConfirmedMode で残せる。</summary>
        public bool _IsSettingsConfirmed()
        {
            return _GetSettingsState() == StateConfirmed;
        }

        /// <summary>
        /// Bot の部品が物理の更新ごとに読む、<see cref="_IsSettingsConfirmed"/> と同じ判定。参照の確かめ（全車を回る）だけは 1 フレームに 1 回にまとめる。
        /// 車両ごとに毎回数えると、台数の 2 乗で重くなる。車両ごとの条件は、Bot の部品がまとめずに確かめる。
        /// </summary>
        public bool _IsConfirmedForBot()
        {
            if (Time.frameCount != _botConfigFrame)
            {
                _botConfigFrame = Time.frameCount;
                _botConfigReady = _ConfigReady();
            }

            return _started && _botConfigReady && settingsState == StateConfirmed;
        }

        /// <summary>全車の完了を、R が変わらない限り 1 フレームに 1 回だけ数える。<see cref="_IsConfirmedForBot"/> が true のときに読む。</summary>
        public bool _IsSettledForBot()
        {
            if (Time.frameCount != _botSettledFrame || resetController.request != _botSettledRequest)
            {
                _botSettledFrame = Time.frameCount;
                _botSettledRequest = resetController.request;
                _botSettled = resetController._IsAllSettledForControl();
            }

            return _botSettled;
        }

        public int _GetSettingsState()
        {
            if (!_started)
            {
                return StateUninitialized;
            }

            return _ConfigReady() ? settingsState : StateMisconfigured;
        }

        /// <summary>最後に確定したモード。確定値を一度も知らなければ Unknown（「なし」とは別）。使ってよいかは <see cref="_IsSettingsConfirmed"/> で見る。</summary>
        public int _GetConfirmedMode(int modeIndex)
        {
            return _HasRow(modeIndex) ? ModeOf(acceptedEntries[modeIndex]) : Unknown;
        }

        public int _GetConfirmedRevision(int revisionIndex)
        {
            return _HasRow(revisionIndex) ? RevisionOf(acceptedEntries[revisionIndex]) : Unknown;
        }

        /// <summary>最後に確定した行の格納値（改訂番号×4＋モード）。</summary>
        public int _GetConfirmedEntry(int entryIndex)
        {
            return _HasRow(entryIndex) ? acceptedEntries[entryIndex] : Unknown;
        }

        private bool _HasRow(int index)
        {
            return _started && _hasAccepted && index >= 0 && index < acceptedEntries.Length;
        }

        /// <summary>この端末で押した要求の行方（Pending…）。時間切れは読むときに決めるので、毎フレームの処理は要らない。</summary>
        public int _GetPendingState(int pendingIndex)
        {
            if (pendingIndex < 0 || pendingIndex >= pendingStates.Length)
            {
                return PendingNone;
            }

            return DisplayedPending(pendingStates[pendingIndex], Time.realtimeSinceStartup - pendingTimes[pendingIndex]);
        }

        /// <summary>行の変更を保留する理由（Hold…）。HP 0・有人・車両の所有は理由にしない（次の復活や降車の後の設定を先に選べるように）。</summary>
        public int _GetHoldReason(int holdIndex)
        {
            int current = _GetSettingsState();
            return _HoldReasonOf(holdIndex, current, current == StateConfirmed && resetController._IsAllSettledForControl());
        }

        private int _HoldReasonOf(int rowIndex, int state, bool settled)
        {
            if (state == StateMisconfigured)
            {
                return HoldMisconfigured;
            }

            if (rowIndex < 0 || (acceptedEntries.Length > 0 && rowIndex >= acceptedEntries.Length))
            {
                return HoldBadRow;
            }

            if (state == StateWaitingPublish)
            {
                return HoldWaitingPublish;
            }

            if (state == StateHandover)
            {
                return HoldHandover;
            }

            if (state != StateConfirmed)
            {
                return HoldWaitingSync;
            }

            if (!settled)
            {
                return HoldReset;
            }

            if (_GetPendingState(rowIndex) == PendingRequested)
            {
                return HoldPending;
            }

            return RevisionOf(acceptedEntries[rowIndex]) >= MaxRevision ? HoldRevisionLimit : HoldNone;
        }

        /// <summary>この端末から見て、行をこのモードへ変える要求を始められる。今の確定値と同じモードは要求にしない。</summary>
        public bool _CanRequestMode(int checkedIndex, int checkedMode)
        {
            return IsSelectable(checkedMode) && _GetHoldReason(checkedIndex) == HoldNone && ModeOf(acceptedEntries[checkedIndex]) != checkedMode;
        }

        // ---- 変更の要求 ----

        /// <summary>
        /// 押す入口（パネルが呼ぶ）。見えている改訂と R を添えて、オーナーへ 1 回だけ要求する。true は要求を始めたことだけを表し、受理は _GetPendingState で見る。
        /// 受付が代わっても、時間が切れても、自動では送り直さない。間にほかの人が選び直した設定を、古い押下で上書きしないため。
        /// </summary>
        public bool _RequestMode(int requestedIndex, int requestedMode)
        {
            if (!_CanRequestMode(requestedIndex, requestedMode))
            {
                return false;
            }

            pendingStates[requestedIndex] = PendingRequested;
            pendingModes[requestedIndex] = requestedMode;
            pendingRevisions[requestedIndex] = RevisionOf(acceptedEntries[requestedIndex]);
            pendingRequests[requestedIndex] = resetController.request;
            pendingTimes[requestedIndex] = Time.realtimeSinceStartup;
            sentRequests++;
            _QueueDisplay();
            if (isOwnerMode)
            {
                // 自分宛てのイベントの往復は待たないが、確かめは同じものを通す。
                VRCPlayerApi local = Networking.LocalPlayer;
                incomingPlayer = Utilities.IsValid(local) ? local.playerId : NoPlayer;
                incomingIndex = requestedIndex;
                incomingRevision = pendingRevisions[requestedIndex];
                incomingRequest = pendingRequests[requestedIndex];
                incomingMode = requestedMode;
                _AcceptRequest();
                return true;
            }

            SendCustomNetworkEvent(NetworkEventTarget.Owner, nameof(ReceiveModeRequest), requestedIndex, pendingRevisions[requestedIndex],
                pendingRequests[requestedIndex], requestedMode);
            return true;
        }

        /// <summary>
        /// 要求の入口（オーナー宛ての引数つきのネットワークのイベント）。ネットワークから呼べるのはこれだけ。
        /// 送った人は NetworkCalling.CallingPlayer で知る（要求に入れない）。確かめは _AcceptRequest。
        /// </summary>
        [NetworkCallable(MaxRequestsPerSecond)]
        public void ReceiveModeRequest(int index, int baseRevision, int baseRequest, int desiredMode)
        {
            VRCPlayerApi caller = NetworkCalling.CallingPlayer;
            incomingPlayer = Utilities.IsValid(caller) ? caller.playerId : NoPlayer;
            incomingIndex = index;
            incomingRevision = baseRevision;
            incomingRequest = baseRequest;
            incomingMode = desiredMode;
            _AcceptRequest();
        }

        /// <summary>
        /// 受けた要求（incoming…）を確かめ、通ればその行だけ改訂を進めて、最新の全行の送信を頼む。
        /// 改訂は、公開が済んだ値ではなく受理した最新の値（workingEntries）と比べる。公開を待つ間に届いた同じ行の 2 件目を通さないため。
        /// ClientSim はオーナー宛てのイベントをいつも自分で実行し、送った人も自分になるので、PlayMode のテストはここへ直接入れる。
        /// </summary>
        public void _AcceptRequest()
        {
            int index = incomingIndex;
            bool sender = incomingPlayer != NoPlayer && Utilities.IsValid(VRCPlayerApi.GetPlayerById(incomingPlayer));
            bool row = _ConfigReady() && index >= 0 && index < workingEntries.Length;
            int current = row ? workingEntries[index] : Unpublished;
            int request = row ? resetController.request : Unknown;
            bool settled = row && resetController._IsAllSettledForControl();
            int result = ClassifyRequest(isOwnerMode && _IsLocalOwner(), sender, _started && settingsState == StateConfirmed, row, incomingMode,
                incomingRequest, request, settled, incomingRevision, current);
            lastRequestResult = result;
            if (result != RequestUse)
            {
                return;
            }

            workingEntries[index] = Pack(RevisionOf(current) + 1, incomingMode);
            acceptedRequests++;
            _QueueSend();
        }

        /// <summary>確定値が進んだ行の、この端末で押した要求の行方を決める。未確認にした後に届いた確定値でも決める。</summary>
        private void _SettlePending()
        {
            for (int index = 0; index < pendingStates.Length; index++)
            {
                pendingStates[index] = ResolvePending(pendingStates[index], pendingRevisions[index], pendingModes[index], acceptedEntries[index]);
            }
        }

        // ---- 所有と引継ぎ ----

        public override void OnOwnershipTransferred(VRCPlayerApi player)
        {
            bool owner = _IsLocalOwner();

            // Start からずっと自分がオーナーなら、この通知はほかの人がいた形跡にならない。
            if (!_started || !owner || !_ownedAtStart)
            {
                _foreign = true;
            }

            if (!_started || (owner && isOwnerMode) || !_EnsureArrays())
            {
                return;
            }

            if (owner && !_foreign)
            {
                // 初代のオーナーになり得る。ネットワークの初期化を待っている _Initialize に任せる。
                return;
            }

            _ApplyOwnership(owner);
        }

        /// <summary>
        /// 所有の変化を反映する。前の所有の間の未公開の変更と送信は捨て、公開が済んだ確定値だけから続ける。
        /// 確定値と今の同期変数を照合し、確かめられなければ保留する。確定値がなければ、初代と言えるときだけ全車「なし」で始める。
        /// 引き継いだだけでは送らない。同じ値の送り直しでは、受け損ねた改訂の有無は分からないため。
        /// </summary>
        private void _ApplyOwnership(bool owner)
        {
            if (_inFlight)
            {
                // 送信の結果が分からない。相手に届いていれば、確定値はもう古い。
                _unresolved = true;
            }

            _QueueDisplay();
            ownerGeneration++;
            isOwnerMode = owner;
            _inFlight = false;
            sendPending = false;
            if (_hasAccepted)
            {
                Copy(acceptedEntries, workingEntries);
                int relation = CompareEntries(syncEntries, acceptedEntries, true);

                // 使えない配列と古い配列は、受けたときに捨てたもの。確定値より新しいか食い違うときだけ、確定値を疑う。
                // 疑いは印に残す。根拠の配列は、保留中の送信の準備で消えることがある。
                _unresolved = _unresolved || relation == EntriesNewer || relation == EntriesConflict;
                settingsState = _unresolved ? StateHandover : StateConfirmed;
                return;
            }

            if (!owner)
            {
                settingsState = StateWaitingSync;
                return;
            }

            if (_foreign || _unresolved || YakimaTankResetController.HasEarlierPlayer())
            {
                settingsState = StateHandover;
                return;
            }

            settingsState = StateWaitingPublish;
            for (int index = 0; index < workingEntries.Length; index++)
            {
                workingEntries[index] = Pack(0, ModeNone);
            }

            _QueueSend();
        }

        /// <summary>食い違う設定を受けた。未公開の変更は捨てて保留する。過去の確定値は表示のために残す。</summary>
        private void _HoldForConflict()
        {
            _QueueDisplay();
            _unresolved = true;
            _inFlight = false;
            sendPending = false;
            if (_hasAccepted)
            {
                Copy(acceptedEntries, workingEntries);
            }

            if (_started)
            {
                settingsState = StateHandover;
            }
        }

        // ---- 送信 ----

        /// <summary>最新の値の送信を頼む。送信中か送り直しの予約中なら、その後の送信に載るので頼まない。</summary>
        private void _QueueSend()
        {
            sendPending = true;
            if (!_inFlight && !retryScheduled)
            {
                _RequestSend();
            }
        }

        private void _RequestSend()
        {
            requestedCount++;
            RequestSerialization();
        }

        /// <summary>sendPending は所有が変わるたびに下ろすので、前の所有の間に入れた予約が残っていても、古い設定は送らない。</summary>
        public void _RetrySend()
        {
            retryScheduled = false;
            if (sendPending && !_inFlight && isOwnerMode && _IsLocalOwner())
            {
                _RequestSend();
            }
        }

        private void _ClearSync()
        {
            int[] cleared = new int[acceptedEntries.Length];
            for (int index = 0; index < cleared.Length; index++)
            {
                cleared[index] = Unpublished;
            }

            syncEntries = cleared;
        }

        /// <summary>
        /// 送る直前に、実際のオーナーで、送ってよい設定を持つかを確かめて版を固定する。
        /// 途中参加の人のために VRChat が始めた送信でも呼ばれるので、保留中は受けた側が必ず捨てる値にする。
        /// </summary>
        public override void OnPreSerialization()
        {
            if (!isOwnerMode || !_IsLocalOwner() || workingEntries.Length == 0)
            {
                return;
            }

            if (settingsState != StateConfirmed && settingsState != StateWaitingPublish)
            {
                _ClearSync();
                return;
            }

            if (syncEntries == null || syncEntries.Length != workingEntries.Length)
            {
                syncEntries = new int[workingEntries.Length];
            }

            Copy(workingEntries, sendingEntries);
            Copy(sendingEntries, syncEntries);
            _inFlight = true;
            _sendGeneration = ownerGeneration;
        }

        /// <summary>
        /// 成功したら、送った版だけを確定値にする（送信中に受理した変更は、続けて送る）。
        /// 失敗したら、確定値はそのままにして、少し置いて最新の値を送り直す。所有が変わった後に届いた結果は使わない。
        /// </summary>
        public override void OnPostSerialization(SerializationResult result)
        {
            if (!_inFlight || _sendGeneration != ownerGeneration || !isOwnerMode || !_IsLocalOwner())
            {
                return;
            }

            _inFlight = false;
            if (!result.success)
            {
                failedCount++;
                sendPending = true;

                // 届かなかった版を同期変数に残すと、所有を失ったときに公開済みの値と見分けられない。
                if (_hasAccepted)
                {
                    Copy(acceptedEntries, syncEntries);
                }
                else
                {
                    _ClearSync();
                }

                if (!retryScheduled)
                {
                    retryScheduled = true;
                    SendCustomEventDelayedSeconds(nameof(_RetrySend), RetryDelay);
                }

                return;
            }

            sentCount++;
            lastSentBytes = result.byteCount;
            Copy(sendingEntries, acceptedEntries);
            _hasAccepted = true;
            settingsState = StateConfirmed;
            sendPending = !SameEntries(workingEntries, acceptedEntries);
            _SettlePending();
            _QueueDisplay();
            if (sendPending)
            {
                _QueueSend();
            }
        }

        // ---- 受信 ----

        public override void OnDeserialization(DeserializationResult result)
        {
            _AcceptState();
        }

        /// <summary>
        /// 受けた配列（同期変数）を全行確かめてから、まとめて使う。1 行でも使えなければ、ほかの行も使わない。Start の前に届いても覚える。
        /// オーナーになった後に前のオーナーの設定が遅れて届くことがあるので、オーナーでも確かめる。受理した最新の値より新しければ引き継ぎ、食い違えば保留する。
        /// PlayMode のテストはここへ直接入れる。
        /// </summary>
        public void _AcceptState()
        {
            if (!_started)
            {
                _foreign = true;
            }

            if (!_EnsureArrays())
            {
                rejectedCount++;
                return;
            }

            // 保留中と、オーナーでないときの workingEntries は、確定値と同じ。
            int relation = CompareEntries(syncEntries, workingEntries, _hasAccepted);
            if (relation == EntriesInvalid || relation == EntriesStale)
            {
                rejectedCount++;
                return;
            }

            if (relation == EntriesConflict)
            {
                rejectedCount++;
                _HoldForConflict();
                return;
            }

            if (relation == EntriesSame && settingsState == StateConfirmed)
            {
                return;
            }

            Copy(syncEntries, acceptedEntries);
            Copy(syncEntries, workingEntries);
            _hasAccepted = true;
            _foreign = true;
            _unresolved = false;
            _inFlight = false;
            sendPending = false;
            if (_started)
            {
                settingsState = StateConfirmed;
                if (!isOwnerMode && _IsLocalOwner())
                {
                    // 初期化を待つ間か、所有権の通知より先に届いた。オーナーの処理をここで始める（後の通知は重ねて処理しない）。
                    _ApplyOwnership(true);
                }
            }

            _SettlePending();
            _QueueDisplay();
        }

        // ---- 計算（EditMode で確かめる） ----

        public static int Pack(int revision, int mode)
        {
            return revision * ModeCount + mode;
        }

        /// <summary>格納値のモード。負の値（未公開）には使わない。</summary>
        public static int ModeOf(int entry)
        {
            return entry % ModeCount;
        }

        public static int RevisionOf(int entry)
        {
            return entry / ModeCount;
        }

        public static bool IsSelectable(int mode)
        {
            return mode >= ModeNone && mode <= ModeAttack;
        }

        /// <summary>格納値として正しいか。負と予約値は使わない。改訂 0 は最初の値なので「なし」だけ。改訂の上限は、負でない整数なら越えない。</summary>
        public static bool IsValidEntry(int entry)
        {
            return entry >= 0 && ModeOf(entry) != ModeReserved && (RevisionOf(entry) > 0 || ModeOf(entry) == ModeNone);
        }

        /// <summary>
        /// 受けた配列と知っている配列の関係。hasKnown が false なら、正しい配列はどれも新しい。
        /// 同じ改訂で値が違う行があれば食い違い。新しい行と古い行が混ざる配列も、1 本の履歴からは生まれないので、遅着ではなく食い違いにする。
        /// </summary>
        public static int CompareEntries(int[] received, int[] known, bool hasKnown)
        {
            if (received == null || known == null || received.Length == 0 || received.Length != known.Length)
            {
                return EntriesInvalid;
            }

            bool newer = false;
            bool older = false;
            bool conflict = false;
            for (int index = 0; index < received.Length; index++)
            {
                if (!IsValidEntry(received[index]))
                {
                    return EntriesInvalid;
                }

                int receivedRevision = RevisionOf(received[index]);
                int knownRevision = RevisionOf(known[index]);
                newer = newer || receivedRevision > knownRevision;
                older = older || receivedRevision < knownRevision;
                conflict = conflict || (receivedRevision == knownRevision && received[index] != known[index]);
            }

            if (!hasKnown)
            {
                return EntriesNewer;
            }

            if (conflict || (newer && older))
            {
                return EntriesConflict;
            }

            if (newer)
            {
                return EntriesNewer;
            }

            return older ? EntriesStale : EntriesSame;
        }

        /// <summary>
        /// オーナーが要求を使うか。返すのは RequestUse か、外れた理由。確かめる順は、所有・送った人・設定の確定・行・希望・R・全車の完了・改訂・同値・改訂の上限。
        /// 改訂を同値より先に見る。古い改訂の押下は、たまたま今の値と同じでも、見ていた設定が違うため。
        /// </summary>
        public static int ClassifyRequest(bool owner, bool validSender, bool confirmed, bool rowReady, int desiredMode, int baseRequest, int currentRequest,
            bool settled, int baseRevision, int currentEntry)
        {
            if (!owner)
            {
                return RequestNotOwner;
            }

            if (!validSender)
            {
                return RequestWrongSender;
            }

            if (!confirmed)
            {
                return RequestNotConfirmed;
            }

            if (!rowReady || !IsValidEntry(currentEntry))
            {
                return RequestBadRow;
            }

            if (!IsSelectable(desiredMode))
            {
                return RequestBadMode;
            }

            if (baseRequest < 0 || baseRequest != currentRequest)
            {
                return RequestOtherReset;
            }

            if (!settled)
            {
                return RequestResetInProgress;
            }

            if (baseRevision != RevisionOf(currentEntry))
            {
                return RequestOtherRevision;
            }

            if (desiredMode == ModeOf(currentEntry))
            {
                return RequestSame;
            }

            return RevisionOf(currentEntry) >= MaxRevision ? RequestLimit : RequestUse;
        }

        /// <summary>押した要求の行方。確定値の改訂が、押したときの改訂より進んだら決まる。未確認にした後でも決める。</summary>
        public static int ResolvePending(int pending, int baseRevision, int desiredMode, int entry)
        {
            if (pending != PendingRequested || RevisionOf(entry) <= baseRevision)
            {
                return pending;
            }

            return ModeOf(entry) == desiredMode ? PendingApplied : PendingOther;
        }

        /// <summary>表示する行方。要求中のまま <see cref="PendingTimeout"/> を過ぎたら未確認。</summary>
        public static int DisplayedPending(int pending, float elapsed)
        {
            return pending == PendingRequested && elapsed >= PendingTimeout ? PendingUnconfirmed : pending;
        }

        private static bool SameEntries(int[] left, int[] right)
        {
            for (int index = 0; index < left.Length; index++)
            {
                if (left[index] != right[index])
                {
                    return false;
                }
            }

            return true;
        }

        private static void Copy(int[] from, int[] to)
        {
            for (int index = 0; index < from.Length; index++)
            {
                to[index] = from[index];
            }
        }
    }
}
