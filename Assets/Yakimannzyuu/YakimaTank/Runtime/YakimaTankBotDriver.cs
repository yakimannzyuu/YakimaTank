using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 車両 1 台分の Bot の操作資格と、入力の要求（#6 の B1）と、経路の巡回（B2）。車両のオーナーの端末でだけ資格が成り立つ。
    /// 所有権は、空席で武器だけがずれたときに車体のオーナーへ合わせるだけで（<see cref="_AlignWeapon"/>）、車体は取りに行かない。
    /// Bot が操作してよいかを決めるのはここだけ。採用入力の確定は車両（<see cref="YakimaTankVehicle"/>）が行い、ここからは書かない
    /// （止める処理が、後から座った人の入力を消さないように）。
    /// 巡回（<see cref="_Patrol"/>）は、生成が入れた経路 <see cref="route"/> を順にたどるだけで、障害物は避けない。進めなければ短く後退して切り返し、
    /// それでもだめなら次の点へ替える。経路がなければ走らない。照準・発射の要求は武器へつないでいないので、「攻撃もする」でも走るだけ。
    /// 車両の Prefab ではなく管理パネルの行に置き、一覧と番号から車両を引く。出し直した車両へも、次の更新で自分を渡し直す。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankBotDriver : UdonSharpBehaviour
    {
        // 操作を保留する理由（holdReason）。番号の順に確かめ、最初に当たった物を出す。
        public const int HoldNone = 0;

        /// <summary>一覧に登録された車両がないか、部品が欠けている。</summary>
        public const int HoldMisconfigured = 1;

        public const int HoldOccupied = 2;

        /// <summary>座席の通知と同期した運転手の、片方だけが届いた。空席とは決めない。</summary>
        public const int HoldBoarding = 3;

        /// <summary>車体と Life（同じ GameObject）の実際のオーナーでない。</summary>
        public const int HoldNotOwner = 4;

        /// <summary>車体は自分の物だが、武器がほかの人の物。</summary>
        public const int HoldSplitOwnership = 5;

        public const int HoldUnconfirmedState = 6;
        public const int HoldDestroyed = 7;
        public const int HoldSettings = 8;
        public const int HoldModeNone = 9;

        /// <summary>最新の R が、まだ全車で完了していない。</summary>
        public const int HoldReset = 10;

        /// <summary>資格はあるが、たどる経路がない。<see cref="_GetDisplayHold"/> だけが返す（holdReason には入れない）。</summary>
        public const int HoldNoRoute = 11;

        private const int Unseen = -1;

        public const int NoTarget = -1;

        // 巡回の段階（patrolPhase）。
        public const int PhaseCruise = 0;
        public const int PhaseReverse = 1;

        /// <summary>後退で向きを変えた後、その向きのまま少し進む。すぐに目標へ向き直ると、同じ所へ当たり直すため。</summary>
        public const int PhaseDetour = 2;

        /// <summary>切り返してもだめだった。入力を中立にして待ち、次の点へ替える。</summary>
        public const int PhaseWait = 3;

        /// <summary>移動を判断する間隔（秒）。間は同じ要求を使う。</summary>
        public const float ThinkInterval = 0.1f;

        /// <summary>巡回の速さ（m/s）。車両の最高速度がこれより低ければ、そちらに合わせる。</summary>
        public const float CruiseSpeed = 4f;

        /// <summary>点に着いたとみなす水平の距離（m）。</summary>
        public const float ArrivalRadius = 3f;

        /// <summary>点へ近づいて曲がり角の速さまで落とし始める距離（m）と、曲がり角の速さ（m/s）。</summary>
        public const float SlowDistance = 10f;

        public const float CornerSpeed = 1.5f;

        /// <summary>この角度（度）以上ずれていたら、進まずにその場で向きを変える。</summary>
        public const float PivotAngle = 45f;

        /// <summary>操舵をいっぱいに切る角度のずれ（度）。</summary>
        public const float FullSteerAngle = 20f;

        /// <summary>この秒数の間、点へ <see cref="ProgressDistance"/> m 近づきも <see cref="ProgressAngle"/> 度向き直りもしなければ、止まっているとみなす。</summary>
        public const float StuckSeconds = 2f;

        public const float ProgressDistance = 0.5f;
        public const float ProgressAngle = 5f;

        /// <summary>続けて切り返す回数の上限と、止まった所からこれだけ（m）点へ近づけば数え直す距離。</summary>
        public const int MaxRecoveries = 2;

        public const float RecoveredDistance = 5f;
        public const float ReverseSeconds = 1.5f;
        public const float DetourSeconds = 1.5f;
        public const float WaitSeconds = 2f;
        public const float RecoverySpeed = 2f;
        public const float RecoverySteer = 0.6f;

        [Header("生成時に入れる参照")]
        public YakimaTankBotModeSettings settings;

        /// <summary>シーンの車両の一覧の番号。設定の行の番号と同じ。</summary>
        public int vehicleIndex;

        /// <summary>巡回の経路（ワールドの位置）。先頭から順にたどり、終わりの次は <see cref="routeLoopStart"/> へ戻る。その前は開始位置から周回路までの道。</summary>
        public Vector3[] route = new Vector3[0];

        public int routeLoopStart;

        [Header("状態（実行中に変わる。同期しない）")]
        public int holdReason = HoldMisconfigured;

        /// <summary>
        /// 車両が <see cref="YakimaTankVehicle.SetDriveInput"/> の直接の要求を使ってよい。「なし」と確定しているときだけ true。
        /// モードを選んでいる間や、選んだかを知らない間は、資格がなくても直接の要求へは戻さずに止める。
        /// </summary>
        public bool directAllowed;

        // 走行の要求。採用入力とは別の値で、範囲と有限かは車両が採用するときに確かめる。
        public float throttleRequest;
        public float steerRequest;
        public float brakeRequest;

        // 攻撃の要求。武器へはつないでいない。
        public float aimYawRequest;
        public float aimPitchRequest;
        public bool fireRequest;

        /// <summary>要求を全部捨てた数。経路の進み具合など、要求の元になる状態を持つ側は、これが変わったら一緒に捨てる。</summary>
        public int discards;

        /// <summary>攻撃の要求を捨てた数（全部捨てたときも数える）。</summary>
        public int attackDiscards;

        /// <summary>武器の所有を車体のオーナーへ合わせる要求を出した数。</summary>
        public int alignRequests;

        /// <summary>同じ所有の分割が続いている時間（秒）。</summary>
        public float splitSeconds;

        /// <summary>向かっている点の番号。<see cref="NoTarget"/> なら、次の判断で今の位置から決める。</summary>
        public int routeTarget = NoTarget;

        public int patrolPhase = PhaseCruise;

        /// <summary>続けて止まった回数。</summary>
        public int stuckCount;

        private float _nextThink;
        private float _phaseUntil;

        // 止まっているかの測り始め。前より近づくか向き直るたびに進める。
        private bool _measuring;
        private bool _pivoted;
        private float _progressTime;
        private float _bestDistance;
        private float _bestError;
        private float _stuckDistance;

        private YakimaTankVehicle _vehicle;

        /// <summary>武器の所有だけがそろえば資格が成り立つか。最後の <see cref="_Refresh"/> の結果で、全車の完了は含まない。</summary>
        private bool _onlyWeaponMissing;
        private int _splitOwner = YakimaTankSeat.NoPlayer;
        private int _splitEpoch = Unseen;

        // 最後に見た、互いに独立した番号。どれか 1 つから別の番号の変化を決めない。
        private int _seenMode = Unseen;
        private int _seenRevision = Unseen;
        private int _seenRequest = Unseen;
        private int _seenGeneration = Unseen;
        private int _seenEpoch = Unseen;

        private void Update()
        {
            _Refresh();
            _AlignWeapon(Time.deltaTime);
            _Patrol();
        }

        /// <summary>
        /// 空席の車両で武器だけがほかの人の物なら、車体のオーナー（正）である自分へ合わせる。武器のオーナーの側は車体を持たないので何もせず、取り合わない。
        /// すぐに取らないのは、乗車と所有者の交代では車体と武器が別々に届くため。乗車が所有権を待つ最長の時間だけ同じ分割が続いてから、1 回だけ要求する。
        /// 届かなければ、また同じ時間が過ぎてから要求し直す。要求しただけでは資格を変えず、次の <see cref="_Refresh"/> が実際の所有で決める。
        /// </summary>
        private void _AlignWeapon(float deltaTime)
        {
            // 手動リセットの途中は動かさない。設定の側は 1 フレームに 1 回しか数えないので、分割の間だけ毎フレーム見る。
            if (holdReason != HoldSplitOwnership || !_onlyWeaponMissing || !settings._IsSettledForBot())
            {
                splitSeconds = 0f;
                return;
            }

            GameObject weapon = _vehicle.sync.weapon.gameObject;
            VRCPlayerApi local = Networking.LocalPlayer;
            VRCPlayerApi owner = Networking.GetOwner(weapon);

            // もう自分の物なら、オーナーの印が立つ通知を待つだけ。
            if (!Utilities.IsValid(local) || !Utilities.IsValid(owner) || owner.isLocal)
            {
                splitSeconds = 0f;
                return;
            }

            int epoch = _vehicle.sync.epoch;
            if (owner.playerId != _splitOwner || epoch != _splitEpoch)
            {
                _splitOwner = owner.playerId;
                _splitEpoch = epoch;
                splitSeconds = 0f;
            }

            splitSeconds += deltaTime;
            if (splitSeconds < YakimaTankSeat.OwnershipTimeout)
            {
                return;
            }

            splitSeconds = 0f;
            alignRequests++;
            Networking.SetOwner(local, weapon);
        }

        /// <summary>この番号の車両。一覧が受付の一覧と違うか、車両の側の番号と食い違えば null。</summary>
        private YakimaTankVehicleSync _ResolveVehicle()
        {
            if (!Utilities.IsValid(settings) || !Utilities.IsValid(settings.registry) || !Utilities.IsValid(settings.resetController)
                || settings.resetController.registry != settings.registry)
            {
                return null;
            }

            YakimaTankVehicleSync[] vehicles = settings.registry.vehicles;
            if (vehicles == null || vehicleIndex < 0 || vehicleIndex >= vehicles.Length)
            {
                return null;
            }

            YakimaTankVehicleSync found = vehicles[vehicleIndex];
            return Utilities.IsValid(found) && found.registry == settings.registry && found.vehicleIndex == vehicleIndex ? found : null;
        }

        /// <summary>車両へ自分を渡す。引いた車両が代わっていれば、前の車両からは外し、前の車両のための要求を捨てる。</summary>
        private void _Bind(YakimaTankVehicle target)
        {
            if (_vehicle != target)
            {
                if (Utilities.IsValid(_vehicle) && _vehicle.botDriver == this)
                {
                    _vehicle.botDriver = null;
                }

                _vehicle = target;
                splitSeconds = 0f;
                _DiscardAll();
            }

            if (Utilities.IsValid(target) && target.botDriver != this)
            {
                target.botDriver = this;
            }
        }

        /// <summary>
        /// 資格を今の状態で確かめ直し、変化があれば古い要求を捨てる。毎フレームと、車両が入力を採用する直前に呼ぶ。
        /// 所有権・設定・車両の状態は変えない。
        /// </summary>
        public void _Refresh()
        {
            YakimaTankVehicleSync sync = _ResolveVehicle();
            bool registered = Utilities.IsValid(sync) && Utilities.IsValid(sync.vehicle) && Utilities.IsValid(sync.seat)
                              && Utilities.IsValid(sync.weapon) && Utilities.IsValid(sync.vehicle.life);
            if (!registered)
            {
                _Bind(null);
                directAllowed = false;
                _SetHold(HoldMisconfigured);
                return;
            }

            YakimaTankVehicle vehicle = sync.vehicle;
            YakimaTankWeaponSync weapon = sync.weapon;
            YakimaTankLife life = vehicle.life;
            _Bind(vehicle);
            bool settingsConfirmed = settings._IsConfirmedForBot();
            int mode = settings._GetConfirmedMode(vehicleIndex);
            directAllowed = settingsConfirmed && mode == YakimaTankBotModeSettings.ModeNone;

            bool seated = sync.seat.occupantId != YakimaTankSeat.NoPlayer || sync.seat.localSeated;
            bool driven = sync._HasDriver();
            bool ownsBody = sync.isOwnerMode && life.isOwnerMode && YakimaTankVehicle.IsLocallyOwned(sync.gameObject);
            bool ownsWeapon = weapon.isOwnerMode && YakimaTankVehicle.IsLocallyOwned(weapon.gameObject);
            bool confirmed = sync._HasConfirmedState() && life._HasConfirmedState() && weapon._HasConfirmedState();
            int reason = HoldReasonOf(seated, driven, ownsBody, ownsWeapon, confirmed, life.health, settingsConfirmed, mode);
            _onlyWeaponMissing = reason == HoldSplitOwnership
                                 && HoldReasonOf(seated, driven, ownsBody, true, confirmed, life.health, settingsConfirmed, mode) == HoldNone;

            // 全車を数えるのは重いので、ほかの条件がそろったときだけにする。
            if (reason == HoldNone && !settings._IsSettledForBot())
            {
                reason = HoldReset;
            }

            _TrackChanges(mode, settings._GetConfirmedRevision(vehicleIndex), settings.resetController.request, life.respawnGeneration, sync.epoch);
            _SetHold(reason);
        }

        private void _SetHold(int reason)
        {
            if (holdReason == HoldNone && reason != HoldNone)
            {
                _DiscardAll();
            }

            holdReason = reason;
        }

        /// <summary>
        /// 前の状態のための要求を捨てる。同じ番号を受け直しただけでは何もしない。
        /// 車体の世代も見るのは、所有権が更新の間に往復すると、資格の変化としては見えないため。
        /// </summary>
        private void _TrackChanges(int mode, int revision, int request, int generation, int epoch)
        {
            // 改訂が 2 つ以上進んだか、同じモードで改訂だけが進んだのは、見ない間に別のモード（「なし」もあり得る）を通ったとき。
            bool reselected = revision != _seenRevision && (mode == _seenMode || revision != _seenRevision + 1);
            if (reselected || request != _seenRequest || generation != _seenGeneration || epoch != _seenEpoch)
            {
                _DiscardAll();
            }
            else if (mode != _seenMode && mode != YakimaTankBotModeSettings.ModeAttack)
            {
                _DiscardAttack();
            }

            _seenMode = mode;
            _seenRevision = revision;
            _seenRequest = request;
            _seenGeneration = generation;
            _seenEpoch = epoch;
        }

        private void _DiscardAll()
        {
            throttleRequest = 0f;
            steerRequest = 0f;
            brakeRequest = 0f;
            discards++;
            routeTarget = NoTarget;
            patrolPhase = PhaseCruise;
            stuckCount = 0;

            // 全車が一度に動き出しても、判断が同じフレームに重ならないようにずらす。
            _nextThink = Time.time + ThinkInterval * (vehicleIndex % 6) / 6f;
            _DiscardAttack();
        }

        private void _DiscardAttack()
        {
            aimYawRequest = 0f;
            aimPitchRequest = 0f;
            fireRequest = false;
            attackDiscards++;
        }

        /// <summary>走行の要求の入口（自律移動がここへ入れる）。資格がない間は受けずに false。</summary>
        public bool _SetDriveRequest(float botThrottle, float botSteer, float botBrake)
        {
            _Refresh();
            if (holdReason != HoldNone)
            {
                return false;
            }

            throttleRequest = botThrottle;
            steerRequest = botSteer;
            brakeRequest = botBrake;
            return true;
        }

        /// <summary>
        /// パネルに出す保留の理由。ほかの人が担当する車両は、その人の端末の資格を知らないので、この端末に届いた状態と設定から同じ順で決める。
        /// 担当の端末だけが知る理由（引継ぎの基準を確かめられないなど）は出せない。
        /// </summary>
        public int _GetDisplayHold()
        {
            _Refresh();
            int reason = holdReason;
            if (reason == HoldNotOwner)
            {
                YakimaTankVehicleSync sync = _vehicle.sync;
                YakimaTankLife life = _vehicle.life;
                VRCPlayerApi bodyOwner = Networking.GetOwner(sync.gameObject);
                VRCPlayerApi weaponOwner = Networking.GetOwner(sync.weapon.gameObject);
                bool together = Utilities.IsValid(bodyOwner) && Utilities.IsValid(weaponOwner) && bodyOwner.playerId == weaponOwner.playerId;
                bool confirmed = sync._HasConfirmedState() && life._HasConfirmedState() && sync.weapon._HasConfirmedState();
                reason = HoldReasonOf(false, false, true, together, confirmed, life.health, settings._IsConfirmedForBot(), settings._GetConfirmedMode(vehicleIndex));
                if (reason == HoldNone && !settings._IsSettledForBot())
                {
                    reason = HoldReset;
                }
            }

            return reason == HoldNone && !_HasRoute() ? HoldNoRoute : reason;
        }

        // ---- 巡回（B2） ----

        private bool _HasRoute()
        {
            return route != null && route.Length > 1 && routeLoopStart >= 0 && routeLoopStart < route.Length;
        }

        /// <summary>経路の次の点へ向かう走行の要求を作る。資格がない間は何もしない（要求と進み具合は <see cref="_DiscardAll"/> が捨てている）。</summary>
        private void _Patrol()
        {
            if (holdReason != HoldNone || Time.time < _nextThink || !_HasRoute() || !_vehicle.isReady)
            {
                return;
            }

            _nextThink = Time.time + ThinkInterval;
            Transform body = _vehicle.body.transform;
            Vector3 position = body.position;
            if (routeTarget == NoTarget)
            {
                _SetTarget(JoinTarget(route, routeLoopStart, _vehicle.spawnPosition, position));
            }

            if (patrolPhase != PhaseCruise && Time.time >= _phaseUntil)
            {
                _FinishPhase();
            }

            if (patrolPhase != PhaseWait && FlatDistance(position, route[routeTarget]) <= ArrivalRadius)
            {
                stuckCount = 0;
                _SetTarget(NextTarget(routeTarget, routeLoopStart, route.Length));
            }

            float distance = FlatDistance(position, route[routeTarget]);
            float error = HeadingError(body.forward, route[routeTarget] - position);

            // 切り返しの前進の間も測る。壁に当たったまま前進を終えたとき、巡回へ戻ってから数え直すと、続けて押す時間が延びるため。
            if ((patrolPhase == PhaseCruise || patrolPhase == PhaseDetour) && _IsStuck(distance, error))
            {
                _StartRecovery(distance);
            }

            float speed = Vector3.Dot(_vehicle.body.velocity, body.forward);
            if (patrolPhase == PhaseReverse)
            {
                // 続けて止まるたびに、反対の側へ切り返す。
                _SetDriveRequest(-ThrottleFor(RecoverySpeed, -speed), stuckCount % 2 == 1 ? RecoverySteer : -RecoverySteer, 0f);
            }
            else if (patrolPhase == PhaseDetour)
            {
                _SetDriveRequest(ThrottleFor(RecoverySpeed, speed), 0f, 0f);
            }
            else if (patrolPhase == PhaseWait)
            {
                _SetDriveRequest(0f, 0f, 0f);
            }
            else
            {
                float desired = DesiredSpeed(distance, error, Mathf.Min(CruiseSpeed, _vehicle.maxForwardSpeed));
                _SetDriveRequest(ThrottleFor(desired, speed), SteerFor(error), BrakeFor(desired, speed));
            }
        }

        private void _SetTarget(int target)
        {
            routeTarget = target;
            patrolPhase = PhaseCruise;
            _measuring = false;
        }

        private void _FinishPhase()
        {
            if (patrolPhase == PhaseReverse)
            {
                patrolPhase = PhaseDetour;
                _phaseUntil = Time.time + DetourSeconds;
                _measuring = false;
            }
            else if (patrolPhase == PhaseWait)
            {
                stuckCount = 0;
                _SetTarget(NextTarget(routeTarget, routeLoopStart, route.Length));
            }
            else
            {
                patrolPhase = PhaseCruise;
            }
        }

        private void _StartRecovery(float distance)
        {
            stuckCount++;
            _stuckDistance = distance;
            bool giveUp = stuckCount > MaxRecoveries;
            patrolPhase = giveUp ? PhaseWait : PhaseReverse;
            _phaseUntil = Time.time + (giveUp ? WaitSeconds : ReverseSeconds);
        }

        /// <summary>
        /// 点へ近づくか向き直る間は進んでいるとみなす。動いた距離では見ない。壁に沿って滑る車両や、点の周りを回り続ける車両が、進んで見えるため。
        /// </summary>
        private bool _IsStuck(float distance, float error)
        {
            if (stuckCount > 0 && distance < _stuckDistance - RecoveredDistance)
            {
                stuckCount = 0;
            }

            float turn = Mathf.Abs(error);
            if (!_measuring || distance <= _bestDistance - ProgressDistance)
            {
                _measuring = true;
                _pivoted = turn >= PivotAngle;
                _bestDistance = distance;
                _bestError = turn;
                _progressTime = Time.time;
                return false;
            }

            // ぶつかるなどで向きが大きくずれた。その場で向き直る間は近づかないので、ずれた向きから測り直す。
            // 近づくまでに 1 回だけにするのは、向きを乱され続ける車両がいつまでも止まったとみなされないのを防ぐため。
            if (!_pivoted && turn >= PivotAngle)
            {
                _pivoted = true;
                _bestError = turn;
                _progressTime = Time.time;
                return false;
            }

            if (turn <= _bestError - ProgressAngle)
            {
                _bestError = turn;
                _progressTime = Time.time;
                return false;
            }

            return Time.time - _progressTime >= StuckSeconds;
        }

        // ---- 計算（EditMode で確かめる） ----

        public static float FlatDistance(Vector3 a, Vector3 b)
        {
            float x = a.x - b.x;
            float z = a.z - b.z;
            return Mathf.Sqrt(x * x + z * z);
        }

        /// <summary>車体の前から目標の向きまでの、水平の角度（度）。右が正で、操舵の符号と同じ。</summary>
        public static float HeadingError(Vector3 forward, Vector3 toTarget)
        {
            forward.y = 0f;
            toTarget.y = 0f;
            return Vector3.SignedAngle(forward, toTarget, Vector3.up);
        }

        public static float SteerFor(float error)
        {
            return Mathf.Clamp(error / FullSteerAngle, -1f, 1f);
        }

        /// <summary>出したい速さ。向きがずれているほど遅くし、点の手前で曲がり角の速さまで落とす。</summary>
        public static float DesiredSpeed(float distance, float error, float cruise)
        {
            float turn = Mathf.Abs(error);
            if (turn >= PivotAngle)
            {
                return 0f;
            }

            float approach = Mathf.Lerp(Mathf.Min(CornerSpeed, cruise), cruise, (distance - ArrivalRadius) / (SlowDistance - ArrivalRadius));
            return approach * (1f - turn / PivotAngle);
        }

        public static float ThrottleFor(float desired, float speed)
        {
            return Mathf.Clamp01(desired - speed);
        }

        /// <summary>操舵の間はアクセルを離しても惰性で進むので、速すぎる分はブレーキで落とす。0.5 m/s までの超過は見逃す（アクセルと交互に踏まないように）。</summary>
        public static float BrakeFor(float desired, float speed)
        {
            return Mathf.Clamp01((speed - desired - 0.5f) * 0.5f);
        }

        public static int NextTarget(int current, int loopStart, int count)
        {
            return current + 1 < count ? current + 1 : loopStart;
        }

        /// <summary>
        /// 今の位置から一番近い区間の、終わりの点。同じ距離なら経路の順。開始位置から先頭の点までも区間に数えるので、開始位置にいれば先頭から始まる。
        /// 間に壁があるかは見ない。
        /// </summary>
        public static int JoinTarget(Vector3[] points, int loopStart, Vector3 start, Vector3 position)
        {
            int best = 0;
            float bestDistance = SegmentDistance(start, points[0], position);
            for (int index = 1; index <= points.Length; index++)
            {
                int target = index < points.Length ? index : loopStart;
                float distance = SegmentDistance(points[index - 1], points[target], position);
                if (distance < bestDistance)
                {
                    best = target;
                    bestDistance = distance;
                }
            }

            return best;
        }

        public static float SegmentDistance(Vector3 from, Vector3 to, Vector3 position)
        {
            float x = to.x - from.x;
            float z = to.z - from.z;
            float length = x * x + z * z;
            float along = length > 0f ? Mathf.Clamp01(((position.x - from.x) * x + (position.z - from.z) * z) / length) : 0f;
            return FlatDistance(position, new Vector3(from.x + x * along, 0f, from.z + z * along));
        }

        /// <summary>車両ごとの資格。全車の完了（<see cref="HoldReset"/>）だけは、これが HoldNone のときに別に確かめる。</summary>
        public static int HoldReasonOf(bool seated, bool driven, bool ownsBody, bool ownsWeapon, bool confirmed, int health, bool settingsConfirmed, int mode)
        {
            if (seated || driven)
            {
                return seated && driven ? HoldOccupied : HoldBoarding;
            }

            if (!ownsBody)
            {
                return HoldNotOwner;
            }

            if (!ownsWeapon)
            {
                return HoldSplitOwnership;
            }

            // HP は、基準が確定するまで仮の値が入っているので、確定より後に見る。
            if (!confirmed)
            {
                return HoldUnconfirmedState;
            }

            if (health < 1)
            {
                return HoldDestroyed;
            }

            if (!settingsConfirmed)
            {
                return HoldSettings;
            }

            return mode == YakimaTankBotModeSettings.ModeMove || mode == YakimaTankBotModeSettings.ModeAttack ? HoldNone : HoldModeNone;
        }
    }
}
