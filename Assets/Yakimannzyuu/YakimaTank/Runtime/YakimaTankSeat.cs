using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 座席。VRCStation の出入りで、乗車の判定と入力元の有効化を切り替え、降りたら共通操作値と車両の入力を初期値に戻す。
    /// 責任は着席・所有権の確認と、Desktop／VR のどちらを有効にするかまで（3A-3）。採用入力の確定は車両が行い、ここでは決めない。
    /// 自分が座ったら車体（ルート）と武器（Weapon）の両方の所有権を取り、両方そろってから入力を有効にする。
    /// 座席は車体の下にあり、砲塔の下の位置の参照に、位置だけ毎フレーム合わせる（向きは車体のまま）。
    /// 砲塔の子にしない。砲塔と一緒に回ると、車体から見た頭と手の入力に回転が返り、回り続けるため。
    /// 同期変数は持たない。NoVariableSync にするのは、座席の出入りを VRChat がほかの人へ伝えるために、
    /// VRCStation のある GameObject をネットワークの対象にしておくため。
    /// 全体リセット（#7 D3-A）では、座っている人は座ったまま、全車の適用を見届けるまで入力を止める。所有権を待つ乗車は取り消す。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.NoVariableSync)]
    public class YakimaTankSeat : UdonSharpBehaviour
    {
        public const int NoPlayer = -1;

        /// <summary>座ってから所有権が来るのを待つ時間（秒）。所有権の移動を待つには十分で、乗れないまま長く待たせない長さ。</summary>
        public const float OwnershipTimeout = 3f;

        [Header("座席（Play 中に再適用できる）")]
        [Tooltip("自動の位置（砲塔の範囲の上面の中央）から、砲塔から見た向きでずらす量（m）。砲塔が回ると、ずらした位置も一緒に回る")]
        public Vector3 seatOffset;

        [Header("生成で決まる値")]
        public VRCStation station;
        public YakimaTankBoarding boarding;
        public YakimaTankVehicle vehicle;
        public YakimaTankControlState control;
        public YakimaTankDesktopInput desktopInput;
        public YakimaTankVRInput vrInput;
        public YakimaTankVehicleSync sync;
        public YakimaTankWeaponSync weapon;

        /// <summary>生存の状態。破壊の間は乗れず、座っている人を降ろす。</summary>
        public YakimaTankLife life;

        /// <summary>座席の位置の参照（砲塔の下。自動の位置にあり、砲塔が左右 0 度のとき向きは車体と同じ）。</summary>
        public Transform seatAnchor;

        [Header("状態（実行中に変わる）")]
        public int occupantId = NoPlayer;
        public bool localSeated;

        /// <summary>自分が座って、所有権が来るのを待っている。</summary>
        public bool waitingOwnership;

        /// <summary>
        /// 所有権を待ち始めた回数と、待ちの時間切れを確かめた回数。どちらも同じ長さで予約するので、n 回目の確かめは n 回目の待ちのもの。
        /// 待ち始めた時刻と比べないのは、予約の時計と realtimeSinceStartup がずれて、ちょうど 3 秒の確かめが通らないことがあるため。
        /// </summary>
        public int ownershipWaits;
        public int ownershipChecks;

        /// <summary>受付から知らされた最新の R（#7）。同期しない。</summary>
        [Header("全体リセット（#7。実行中に変わる）")]
        public int resetRequest;

        /// <summary>受付が、この端末で全車の適用を見届けたと知らせた R。resetRequest より小さい間は、座った人の入力を止めておく。</summary>
        public int resetSettled;

        /// <summary>座っている自分の入力を、全体リセットのために止めている。</summary>
        public bool inputHeld;

        private void Start()
        {
            _ApplySeatOffset();
        }

        private void LateUpdate()
        {
            _ApplySeatOffset();
        }

        /// <summary>
        /// 位置の参照に、ずらしを足した所へ置く。武器が砲塔を回した後（LateUpdate）に呼ぶ。
        /// ずらしは TransformPoint で求めない。参照の親（砲塔）に拡大縮小があると、ずらしが m にならないため。
        /// </summary>
        public void _ApplySeatOffset()
        {
            if (Utilities.IsValid(seatAnchor))
            {
                transform.position = seatAnchor.position + seatAnchor.rotation * seatOffset;
            }
        }

        /// <summary>車体と武器の両方の所有権を持っているか。</summary>
        private bool _OwnsBoth()
        {
            return (!Utilities.IsValid(sync) || sync.isOwnerMode) && (!Utilities.IsValid(weapon) || weapon.isOwnerMode);
        }

        private bool _IsDestroyed()
        {
            return Utilities.IsValid(life) && life._IsDestroyed();
        }

        /// <summary>乗車の判定から呼ぶ。空いていて、破壊されていなければ自分を座らせる。</summary>
        public void _RequestEnter()
        {
            if (occupantId != NoPlayer || !Utilities.IsValid(station) || _IsDestroyed())
            {
                return;
            }

            VRCPlayerApi player = Networking.LocalPlayer;
            if (Utilities.IsValid(player))
            {
                station.UseStation(player);
            }
        }

        public override void OnStationEntered(VRCPlayerApi player)
        {
            if (!Utilities.IsValid(player))
            {
                return;
            }

            occupantId = player.playerId;
            _UpdateBoarding();
            if (!player.isLocal)
            {
                return;
            }

            localSeated = true;
            if (_OwnsBoth())
            {
                _ActivateDriver();
                return;
            }

            // 2 つの所有権の移動は同時に終わるとは限らないので、両方そろうまで入力を有効にしない。待ちは 1 つで足りる。
            waitingOwnership = true;
            ownershipWaits++;
            if (Utilities.IsValid(sync) && !sync.isOwnerMode)
            {
                Networking.SetOwner(player, sync.gameObject);
            }

            if (Utilities.IsValid(weapon) && !weapon.isOwnerMode)
            {
                Networking.SetOwner(player, weapon.gameObject);
            }

            SendCustomEventDelayedSeconds(nameof(_CheckOwnershipTimeout), OwnershipTimeout);
        }

        /// <summary>
        /// 所有権がそろったら運転手になる。全体リセットの適用を見届ける前なら、入力だけは止めたままにし、見届けたときに戻す
        /// （遅れて届いた所有権の通知だけで入力を戻さない。SPEC §5）。
        /// </summary>
        private void _ActivateDriver()
        {
            waitingOwnership = false;
            bool vr = Networking.LocalPlayer.IsUserInVR();
            if (_IsResetPending())
            {
                _HoldInputs();
            }
            else
            {
                _SelectLocalInputSource(vr);
            }

            if (Utilities.IsValid(weapon))
            {
                weapon._SetAimByRate(vr);
            }

            vehicle._SetLocalDriver(true);
            if (Utilities.IsValid(sync))
            {
                sync._SetDriver(Networking.LocalPlayer.playerId);
            }
        }

        /// <summary>
        /// 車体と武器の同期の Udon が、所有権が移ったときに呼ぶ。両方そろったら入力を有効にし、運転中にどちらかがほかの人へ移ったら降ろす。
        /// 待つ間は、片方だけ来ても降ろさない。もう片方がまだ移っていないのか、ほかの人へ移ったのかを、通知だけでは見分けられないため。
        /// 取り合いで来なかったときは、待ちの時間切れ（3 秒）で降ろす。
        /// </summary>
        public void _OnOwnerChanged()
        {
            if (!localSeated)
            {
                return;
            }

            if (_OwnsBoth())
            {
                if (waitingOwnership)
                {
                    _ActivateDriver();
                }
            }
            else if (!waitingOwnership)
            {
                _ForceExit();
            }
        }

        /// <summary>生存の状態が変わったときに呼ぶ。破壊されたら、自分が座っていれば自分のクライアントで降りる。乗車の判定を直す。</summary>
        public void _OnLifeChanged()
        {
            if (localSeated && _IsDestroyed())
            {
                _ForceExit();
            }

            _UpdateBoarding();
        }

        /// <summary>
        /// 受付が、この端末が知った R を知らせる（#7 D3-A）。新しい R なら、座っている自分は座ったまま（運転手と所有権も保つ）、
        /// 共通操作値と入力元の押下を捨てて入力を止める（走行・旋回は中立、射撃なし）。全車の適用を見届けたら <see cref="_OnResetSettled"/> で戻す。
        /// 所有権を待っている（乗車が成り立つ前の）自分は、その乗車を既存の降り方で取り消す。リセットで所有権は動かさない。
        /// 破壊で降ろされた人は、座っていないので何もしない（座らせ直さない）。
        /// </summary>
        public void _OnResetRequested(int requestValue)
        {
            if (requestValue <= resetRequest)
            {
                return;
            }

            resetRequest = requestValue;
            if (!localSeated)
            {
                return;
            }

            if (waitingOwnership)
            {
                _ForceExit();
                return;
            }

            _HoldInputs();
        }

        /// <summary>
        /// 受付が、この端末で全車の 3 領域が R を適用済みになったのを見届けたと知らせる。止めていた入力を戻す。
        /// 押したままの射撃は離すまで撃たず（入力元が有効にしたときの決まり）、VR のグリップは離して握り直したときを新しい基準にする。
        /// Desktop の照準は、戻した後の視線から決まる（止めている間は共通操作値が中立なので、前の目標へ向かない）。
        /// </summary>
        public void _OnResetSettled(int requestValue)
        {
            if (requestValue <= resetSettled)
            {
                return;
            }

            resetSettled = requestValue;
            if (!inputHeld || _IsResetPending() || !localSeated || waitingOwnership)
            {
                return;
            }

            inputHeld = false;
            bool vr = _SelectLocalInputSource(Networking.LocalPlayer.IsUserInVR());
            if (vr)
            {
                vrInput._WaitGripRelease();
            }
        }

        /// <summary>知っている R の適用を、この端末でまだ見届けていない。</summary>
        private bool _IsResetPending()
        {
            return resetRequest > resetSettled;
        }

        /// <summary>
        /// 自分の入力元を1つだけ有効にする（VR なら VR、そうでなければ Desktop）。有効な入力元は常に1つ以下。
        /// どちらが有効かを返す（武器の照準方式と VR のグリップの扱いに使う）。
        /// </summary>
        private bool _SelectLocalInputSource(bool vr)
        {
            desktopInput._SetActive(!vr);
            vrInput._SetActive(vr);
            return vr;
        }

        /// <summary>自分の入力元を両方止める（保留・降車）。前の入力が共通操作値に残らないよう、呼び出し側で初期値に戻す。</summary>
        private void _DisableLocalInputSources()
        {
            desktopInput._SetActive(false);
            vrInput._SetActive(false);
        }

        /// <summary>入力元を止め、共通操作値を初期値に戻す。座ったまま、運転手と所有権は変えない。</summary>
        private void _HoldInputs()
        {
            inputHeld = true;
            _DisableLocalInputSources();
            control._ResetToDefaults();
        }

        public void _CheckOwnershipTimeout()
        {
            ownershipChecks++;
            if (ownershipChecks == ownershipWaits && localSeated && waitingOwnership)
            {
                _ForceExit();
            }
        }

        private void _ForceExit()
        {
            waitingOwnership = false;
            _ExitLocal();
        }

        /// <summary>降りる入力。VRCStation の標準の降り方は移動の入力でも降りるので止めてあり、ここで降ろす。</summary>
        public override void InputJump(bool value, UdonInputEventArgs args)
        {
            if (value)
            {
                _RequestExit();
            }
        }

        /// <summary>自分が座っていれば降りる。降りる入力から呼ぶ。</summary>
        public void _RequestExit()
        {
            if (localSeated)
            {
                _ExitLocal();
            }
        }

        private void _ExitLocal()
        {
            VRCPlayerApi local = Networking.LocalPlayer;
            if (Utilities.IsValid(local) && Utilities.IsValid(station))
            {
                station.ExitStation(local);
            }
        }

        public override void OnStationExited(VRCPlayerApi player)
        {
            if (!Utilities.IsValid(player))
            {
                return;
            }

            if (player.playerId == occupantId)
            {
                occupantId = NoPlayer;
            }

            if (player.isLocal)
            {
                _ReleaseLocal();
            }

            _UpdateBoarding();
        }

        /// <summary>座っていた人が抜けたとき、座席の出入りの通知が来ないことがあるので、ここでも戻す。</summary>
        public override void OnPlayerLeft(VRCPlayerApi player)
        {
            if (Utilities.IsValid(player) && player.playerId == occupantId)
            {
                occupantId = NoPlayer;
                _UpdateBoarding();
            }
        }

        private void _ReleaseLocal()
        {
            bool wasDriving = localSeated && !waitingOwnership;
            localSeated = false;
            waitingOwnership = false;
            inputHeld = false;
            _DisableLocalInputSources();
            control._ResetToDefaults();
            vehicle._SetLocalDriver(false);
            if (wasDriving && Utilities.IsValid(sync))
            {
                sync._SetDriver(NoPlayer);
            }
        }

        /// <summary>
        /// 座席の出入りの通知で人が座っている間と、同期した運転手がいる間と、破壊の間は、乗車の判定を無効にする
        /// （途中で入った人の画面も同期した運転手と生存の状態で無効になる）。
        /// </summary>
        public void _UpdateBoarding()
        {
            if (Utilities.IsValid(boarding))
            {
                bool driven = Utilities.IsValid(sync) && sync._HasDriver();
                boarding._SetAvailable(occupantId == NoPlayer && !driven && !_IsDestroyed());
            }
        }
    }
}
