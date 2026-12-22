using NUnit.Framework;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>全車両リセットの受付と適用済みの番号の計算（#7 SPEC §3・§5 の RST-REQ／RST-OWN）。</summary>
    public class YakimaTankResetMathTests
    {
        private static int Classify(bool owner = true, bool sender = true, bool ready = true, int baseRequest = 3, int current = 3, bool complete = true)
        {
            return Reset.ClassifyRequest(owner, sender, ready, baseRequest, current, complete);
        }

        [Test]
        public void 受付のオーナーは基準が今のRと同じで前のRが全車で完了していれば要求を使う()
        {
            Assert.That(Classify(), Is.EqualTo(Reset.RequestUse));
            Assert.That(Classify(baseRequest: 0, current: 0), Is.EqualTo(Reset.RequestUse), "最初の押下（R は 0）");
        }

        [Test]
        public void 同じ基準からのRが受理済みなら同時押しや遅れて届いた送り直しは合流して2件にしない()
        {
            Assert.That(Classify(baseRequest: 2, current: 3), Is.EqualTo(Reset.RequestMerged));
            Assert.That(Classify(baseRequest: 2, current: 3, complete: false), Is.EqualTo(Reset.RequestMerged), "進行中でも合流");
        }

        [Test]
        public void 前のRが未完了なら基準が同じでもRを進めず待たせる()
        {
            Assert.That(Classify(complete: false), Is.EqualTo(Reset.RequestHold));
        }

        [Test]
        public void オーナーでない送った人がいない対象がない基準が負や先の要求は使わない()
        {
            Assert.That(Classify(owner: false), Is.EqualTo(Reset.RequestNotOwner), "所有権が移った後に届いた");
            Assert.That(Classify(sender: false), Is.EqualTo(Reset.RequestWrongSender), "送った人がインスタンスにいない");
            Assert.That(Classify(ready: false), Is.EqualTo(Reset.RequestNotReady), "一覧がない・0 台・欠けた車両");
            Assert.That(Classify(current: Reset.Unknown), Is.EqualTo(Reset.RequestNotReady), "受付が R を知らない");
            Assert.That(Classify(baseRequest: -1), Is.EqualTo(Reset.RequestBadBase), "負の基準");
            Assert.That(Classify(baseRequest: 4, current: 3), Is.EqualTo(Reset.RequestAhead), "受付より新しい R を見た人の要求");
        }

        [Test]
        public void 受けたRは形式が同じで送ったことのある値で知っているRより小さくないときだけ使う()
        {
            Assert.That(Reset.IsValidState(Reset.SyncFormat, 3, 2), Is.True, "進んだ R");
            Assert.That(Reset.IsValidState(Reset.SyncFormat, 3, 3), Is.True, "同じ R（オーナーが代わって送り直した）");
            Assert.That(Reset.IsValidState(Reset.SyncFormat, 0, Reset.Unknown), Is.True, "初めて受ける初期基準");
            Assert.That(Reset.IsValidState(Reset.SyncFormat, 2, 3), Is.False, "戻った R");
            Assert.That(Reset.IsValidState(Reset.SyncFormat, Reset.Unknown, Reset.Unknown), Is.False, "オーナーが一度も送っていない既定値");
            Assert.That(Reset.IsValidState(2, 3, 2), Is.False, "形式");
        }

        [Test]
        public void 領域はオーナーで始まっていて知っているRが適用済みより新しく同じRの適用をまだ始めていないときだけ適用を始める()
        {
            Assert.That(Reset.ShouldStartReset(true, true, 2, 1, 1), Is.True);
            Assert.That(Reset.ShouldStartReset(false, true, 2, 1, 1), Is.False, "Start の前（R が先に届いた）");
            Assert.That(Reset.ShouldStartReset(true, false, 2, 1, 1), Is.False, "オーナーでない（R が先に届いた）");
            Assert.That(Reset.ShouldStartReset(true, true, 2, 2, 2), Is.False, "既に適用済み");
            Assert.That(Reset.ShouldStartReset(true, true, 2, 3, 3), Is.False, "状態が先に届いて新しい番号を適用済み");
            Assert.That(Reset.ShouldStartReset(true, true, 2, 1, 2), Is.False, "同じ R の適用を始めて終わっていない");
            Assert.That(Reset.ShouldStartReset(true, true, 2, Reset.Unknown, Reset.Unknown), Is.False, "適用済みの番号が未知");
            Assert.That(Reset.ShouldStartReset(true, true, 0, 0, 0), Is.False, "R は 0（手動リセット 0 件）");
        }

        [Test]
        public void 領域の基準は受けた番号を引き継ぎ未知なら初期基準の0()
        {
            Assert.That(Reset.ResetBaseline(3), Is.EqualTo(3), "受けた状態の番号を引き継ぐ");
            Assert.That(Reset.ResetBaseline(0), Is.EqualTo(0), "初期基準");
            Assert.That(Reset.ResetBaseline(Reset.Unknown), Is.EqualTo(0), "受けずにオーナーになった");
            Assert.That(Reset.ResetBaseline(-5), Is.EqualTo(0), "負は未知として扱う");
        }

        [Test]
        public void 適用済みの番号は今のオーナーが始めた新しいRのときだけ進む()
        {
            Assert.That(Reset.CompletedResetApplied(true, true, 2, 1), Is.EqualTo(2), "初期化を終えたオーナー");
            Assert.That(Reset.CompletedResetApplied(true, true, 1, 1), Is.EqualTo(1), "同じRを二度進めない");
            Assert.That(Reset.CompletedResetApplied(true, true, 1, 2), Is.EqualTo(2), "古い適用で戻さない");
            Assert.That(Reset.CompletedResetApplied(false, true, 2, 1), Is.EqualTo(1), "オーナーモードでない");
            Assert.That(Reset.CompletedResetApplied(true, false, 2, 1), Is.EqualTo(1), "所有権を失っていたら書かない");
        }

        [Test]
        public void 一台は三つの領域がどれもRを適用済みのときだけ数え一つでも未完や未知なら数えない()
        {
            Assert.That(Reset.IsVehicleApplied(2, 2, 2, 2), Is.True);
            Assert.That(Reset.IsVehicleApplied(2, 3, 2, 2), Is.True, "先に新しい番号を適用した領域がある");
            Assert.That(Reset.IsVehicleApplied(2, 2, 2, 1), Is.False, "武器だけ未完");
            Assert.That(Reset.IsVehicleApplied(2, 1, 2, 2), Is.False, "車体だけ未完");
            Assert.That(Reset.IsVehicleApplied(2, 2, 1, 2), Is.False, "Life だけ未完");
            Assert.That(Reset.IsVehicleApplied(0, 0, 0, Reset.Unknown), Is.False, "状態を受けていない領域は R が 0 でも数えない");
            Assert.That(Reset.IsVehicleApplied(Reset.Unknown, 0, 0, 0), Is.False, "R を知らない");
        }

        [Test]
        public void 上限を超えた番号とRは使わず受付は上限のRから先へ進めない()
        {
            Assert.That(Reset.IsAppliedValid(Reset.MaxRequest, 0), Is.True, "上限ちょうどの適用済みの番号");
            Assert.That(Reset.IsAppliedValid(Reset.MaxRequest + 1, 0), Is.False, "上限を超えた適用済みの番号");
            Assert.That(Reset.IsAppliedValid(int.MaxValue, 0), Is.False, "int の最大の適用済みの番号");
            Assert.That(Reset.IsValidState(Reset.SyncFormat, Reset.MaxRequest, 0), Is.True, "上限ちょうどの R");
            Assert.That(Reset.IsValidState(Reset.SyncFormat, Reset.MaxRequest + 1, 0), Is.False, "上限を超えた R");
            Assert.That(Classify(baseRequest: Reset.MaxRequest, current: Reset.MaxRequest), Is.EqualTo(Reset.RequestLimit), "上限の R から先");
            Assert.That(Classify(baseRequest: Reset.MaxRequest - 1, current: Reset.MaxRequest - 1), Is.EqualTo(Reset.RequestUse), "上限の 1 つ手前からは進める");
        }

        [Test]
        public void 砲弾と武器の状態は番号が知っているRより小さいときだけ前のRに属する()
        {
            Assert.That(Reset.IsBeforeReset(0, 1), Is.True, "手動リセットの前に撃った弾・前の R の状態");
            Assert.That(Reset.IsBeforeReset(1, 1), Is.False, "今の R の弾");
            Assert.That(Reset.IsBeforeReset(2, 1), Is.False, "R より先に届いた状態の新しい R の弾（遅い R で止めない）");
            Assert.That(Reset.IsBeforeReset(0, 0), Is.False, "手動リセット 0 件");
        }

        [Test]
        public void 撃った側は弾のRと知っているRと相手のLifeの適用済みの番号がそろうときだけ申告し相手を受けていなければRが0の間だけ申告する()
        {
            Assert.That(Reset.ShouldReportHit(1, 1, 1), Is.True, "そろっている");
            Assert.That(Reset.ShouldReportHit(0, 0, 0), Is.True, "手動リセット 0 件");
            Assert.That(Reset.ShouldReportHit(0, 0, Reset.Unknown), Is.True, "相手の Life を受けていない（R が 0 の間は #7 の前と同じ）");
            Assert.That(Reset.ShouldReportHit(1, 1, Reset.Unknown), Is.False, "相手の Life を受けていない（R が 1 以上）");
            Assert.That(Reset.ShouldReportHit(0, 0, 1), Is.False, "相手の新しい Life が先に届いた（前の R の弾を新しい世代宛てに申告しない）");
            Assert.That(Reset.ShouldReportHit(1, 1, 0), Is.False, "相手の新しい Life をまだ見ていない");
            Assert.That(Reset.ShouldReportHit(0, 1, 0), Is.False, "境界の前の弾（止め損ねた弾）");
        }

        [Test]
        public void Lifeの世代の変化は適用済みの番号が前に見た値と初期基準より進んだときだけ手動リセットとみなす()
        {
            Assert.That(Reset.IsManualRenewal(1, 0), Is.True, "手動リセットで世代が進んだ");
            Assert.That(Reset.IsManualRenewal(3, 1), Is.True, "通常の復活と手動リセットが 1 回の通知にまとまった");
            Assert.That(Reset.IsManualRenewal(1, 1), Is.False, "手動リセットの後の通常の復活");
            Assert.That(Reset.IsManualRenewal(0, Reset.Unknown), Is.False, "初めて見た初期基準（通常の復活）");
            Assert.That(Reset.IsManualRenewal(2, Reset.Unknown), Is.True, "初めて見た番号が初期基準より進んでいる");
            Assert.That(Reset.IsManualRenewal(Reset.Unknown, Reset.Unknown), Is.False, "Life の番号が未知");
        }

        // ---- 表示（R5。SPEC §2 の RST-UI） ----

        private static int Status(bool hasList = true, int total = 2, bool ready = true, int request = 1, bool pending = false, int applied = 2)
        {
            return Reset.DisplayStatus(hasList, total, ready, request, pending, applied);
        }

        [Test]
        public void 表示は押した端末の受理待ちを要求中にし受けたRでは確かめた台数でリセット中にし全車の適用で完了にする()
        {
            Assert.That(Status(request: 0, pending: true), Is.EqualTo(Reset.StatusRequested), "押して受理を待つ");
            Assert.That(Status(request: 1, applied: 1), Is.EqualTo(Reset.StatusResetting), "受理された R を 1 台だけ確かめた");
            Assert.That(Status(request: 1, applied: 0), Is.EqualTo(Reset.StatusResetting), "受理された R をまだ 1 台も確かめていない");
            Assert.That(Status(request: 1, applied: 2), Is.EqualTo(Reset.StatusDone), "全車が適用した");
            Assert.That(Status(request: 0, applied: 2), Is.EqualTo(Reset.StatusReady), "手動リセット 0 件で全車がそろった（完了ではない）");
            Assert.That(Reset.StatusText(Reset.StatusRequested, 2, 2, false), Does.Contain("REQUESTED"));
            Assert.That(Reset.StatusText(Reset.StatusResetting, 1, 2, true), Does.Contain("RESETTING 1/2"));
            Assert.That(Reset.StatusText(Reset.StatusDone, 6, 6, false), Does.Contain("RESET DONE 6/6"));
        }

        [Test]
        public void 一覧がない0台欠けた車両Rを知らない状態を受けていない受理されない押下では理由を出し完了を出さない()
        {
            var cases = new (int status, int expected, string why)[]
            {
                (Status(hasList: false, total: 0, ready: false, applied: 0), Reset.StatusNoVehicles, "一覧がない"),
                (Status(total: 0, ready: false, applied: 0), Reset.StatusNoVehicles, "0 台（0/0 を完了にしない）"),
                (Status(ready: false, applied: 0), Reset.StatusMissing, "一覧の車両が欠けた"),
                (Status(request: Reset.Unknown, applied: 0), Reset.StatusSyncing, "R を受けていない（初参加の直後）"),
                (Status(request: 0, applied: 1), Reset.StatusWaitingStates, "状態を受けていない車両がある"),
                (Status(request: 1, pending: true), Reset.StatusRequested, "受理されない押下（R が進まず要求中のまま）"),
            };
            foreach ((int status, int expected, string why) in cases)
            {
                Assert.That(status, Is.EqualTo(expected), why);
                Assert.That(Reset.IsPressable(status), Is.False, why + "：ボタンの面を明るくした");
                Assert.That(Reset.StatusText(status, 2, 2, false), Does.Not.Contain("DONE"), why + "：完了の文字");
            }
        }

        [Test]
        public void 入力を止めている間はその理由を出し押せる人は誰でもと出しボタンの面は押せるときだけ明るい()
        {
            Assert.That(Reset.StatusText(Reset.StatusResetting, 1, 2, true), Does.Contain("Seated input is paused"));
            Assert.That(Reset.StatusText(Reset.StatusMissing, 0, 2, true), Does.Contain("Seated input is paused"), "欠けた車両で全車の適用を見届けられない間（R4）");
            Assert.That(Reset.StatusText(Reset.StatusDone, 2, 2, false), Does.Not.Contain("paused"));
            Assert.That(Reset.StatusText(Reset.StatusReady, 2, 2, false), Does.Contain("Anyone can press"), "D1-A");
            Assert.That(Reset.StatusText(Reset.StatusMissing, 0, 2, false), Does.Contain("Anyone can press"), "D1-A");
            Assert.That(Reset.IsPressable(Reset.StatusReady), Is.True);
            Assert.That(Reset.IsPressable(Reset.StatusDone), Is.True, "完了の後にもう一度押せる");
            Assert.That(Reset.IsPressable(Reset.StatusResetting), Is.False);
        }

        [Test]
        public void 領域の適用済みの番号は0以上で受理済みより小さくないときだけ使う()
        {
            Assert.That(Reset.IsAppliedValid(0, Reset.Unknown), Is.True);
            Assert.That(Reset.IsAppliedValid(3, 3), Is.True);
            Assert.That(Reset.IsAppliedValid(Reset.Unknown, Reset.Unknown), Is.False, "既定値");
            Assert.That(Reset.IsAppliedValid(-5, Reset.Unknown), Is.False, "負");
            Assert.That(Reset.IsAppliedValid(2, 3), Is.False, "受理済みより古い");
        }

        // ---- 状態の基準と厳密な完了（#6 P1-1） ----

        [Test]
        public void 基準は初代のオーナーと受けた状態と確定した引き継ぎだけを確定とし未知と未確認の引き継ぎは確定にしない()
        {
            Assert.That(Reset.IsBaselineConfirmed(Reset.BaselineInitialOwner), Is.True);
            Assert.That(Reset.IsBaselineConfirmed(Reset.BaselineReceived), Is.True);
            Assert.That(Reset.IsBaselineConfirmed(Reset.BaselineInherited), Is.True);
            Assert.That(Reset.IsBaselineConfirmed(Reset.BaselineUnknown), Is.False);
            Assert.That(Reset.IsBaselineConfirmed(Reset.BaselineUnverified), Is.False);
            Assert.That(Reset.IsBaselineConfirmed(-1), Is.False, "決めていない値");
        }

        [Test]
        public void オーナーになったときの基準は確定していれば引き継ぎ状態を受けていなければ初代と分かるときだけ初代にする()
        {
            foreach (int confirmed in new[] { Reset.BaselineInitialOwner, Reset.BaselineReceived, Reset.BaselineInherited })
            {
                Assert.That(Reset.OwnerBaseline(confirmed, true, true), Is.EqualTo(Reset.BaselineInherited), "確定した基準 " + confirmed + " の引き継ぎ");
            }

            Assert.That(Reset.OwnerBaseline(Reset.BaselineReceived, false, true), Is.EqualTo(Reset.BaselineInherited), "Start の前に状態を受け、Start でオーナー");
            Assert.That(Reset.OwnerBaseline(Reset.BaselineUnknown, false, false), Is.EqualTo(Reset.BaselineInitialOwner), "Start でオーナーで、ほかの人がいた形跡がない");
            Assert.That(Reset.OwnerBaseline(Reset.BaselineUnknown, false, true), Is.EqualTo(Reset.BaselineUnverified), "Start でオーナーだが、ほかの人がいた形跡がある");
            Assert.That(Reset.OwnerBaseline(Reset.BaselineUnknown, true, false), Is.EqualTo(Reset.BaselineUnverified), "状態を受けずに所有権だけが来た");
            Assert.That(Reset.OwnerBaseline(Reset.BaselineUnverified, true, false), Is.EqualTo(Reset.BaselineUnverified), "未確認のまま失って、また受け取った");
        }

        [Test]
        public void 領域の適用は基準が確定し番号がRと完全に一致し別のRの適用中でないときだけ完了にする()
        {
            const int r = 2;
            Assert.That(Reset.IsRegionSettled(r, Reset.BaselineReceived, r, r), Is.True);
            Assert.That(Reset.IsRegionSettled(r, Reset.BaselineReceived, r - 1, r - 1), Is.False, "R−1");
            Assert.That(Reset.IsRegionSettled(r, Reset.BaselineReceived, r + 1, r + 1), Is.False, "R＋1（#7 の照合では適用済みに数える）");
            Assert.That(Reset.IsRegionSettled(r, Reset.BaselineReceived, r, r + 1), Is.False, "次の R を適用中");
            Assert.That(Reset.IsRegionSettled(0, Reset.BaselineInitialOwner, 0, 0), Is.True, "初回の R は 0");
            Assert.That(Reset.IsRegionSettled(0, Reset.BaselineUnknown, 0, 0), Is.False, "R と番号が 0 でも、状態を受けていない");
            Assert.That(Reset.IsRegionSettled(0, Reset.BaselineUnverified, 0, 0), Is.False, "R と番号が 0 でも、未確認の引き継ぎ");
            Assert.That(Reset.IsRegionSettled(Reset.Unknown, Reset.BaselineReceived, Reset.Unknown, Reset.Unknown), Is.False, "R を知らない");
        }

        [Test]
        public void 領域の保留の理由は未確認の引き継ぎと未知と先の番号と適用中を区別する()
        {
            Assert.That(Reset.RegionHoldReason(2, Reset.BaselineReceived, 2, 2), Is.EqualTo(Reset.HoldNone));
            Assert.That(Reset.RegionHoldReason(2, Reset.BaselineUnverified, 2, 2), Is.EqualTo(Reset.HoldUnverifiedOwner));
            Assert.That(Reset.RegionHoldReason(2, Reset.BaselineUnknown, Reset.Unknown, Reset.Unknown), Is.EqualTo(Reset.HoldUnknownState));
            Assert.That(Reset.RegionHoldReason(2, Reset.BaselineReceived, 3, 3), Is.EqualTo(Reset.HoldNewerRegion));
            Assert.That(Reset.RegionHoldReason(2, Reset.BaselineReceived, 1, 1), Is.EqualTo(Reset.HoldResetInProgress));
            Assert.That(Reset.RegionHoldReason(2, Reset.BaselineReceived, 1, 2), Is.EqualTo(Reset.HoldResetInProgress));
        }
    }
}
