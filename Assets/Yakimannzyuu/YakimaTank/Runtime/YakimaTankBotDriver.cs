using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 車両 1 台分の Bot の操作資格と、入力の要求（#6 の B1）。車両のオーナーの端末でだけ資格が成り立つ。
    /// 所有権は、空席で武器だけがずれたときに車体のオーナーへ合わせるだけで（<see cref="_AlignWeapon"/>）、車体は取りに行かない。
    /// Bot が操作してよいかを決めるのはここだけ。採用入力の確定は車両（<see cref="YakimaTankVehicle"/>）が行い、ここからは書かない
    /// （止める処理が、後から座った人の入力を消さないように）。
    /// 走行の要求の入口（<see cref="_SetDriveRequest"/>）はあるが、まだ誰も呼ばないので、モードを選んでも要求は 0 のまま。照準・発射の要求は武器へつないでいない。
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

        private const int Unseen = -1;

        [Header("生成時に入れる参照")]
        public YakimaTankBotModeSettings settings;

        /// <summary>シーンの車両の一覧の番号。設定の行の番号と同じ。</summary>
        public int vehicleIndex;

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

        // ---- 計算（EditMode で確かめる） ----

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
