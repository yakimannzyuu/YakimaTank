using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UdonSharp;
using VRC.SDK3.UdonNetworkCalling;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Bot のモードの設定の格納・受信の検査・変更の受付の計算（#6 SPEC §3 の設定同期）。</summary>
    public class YakimaTankBotModeTests
    {
        private static int[] Entries(params (int revision, int mode)[] rows)
        {
            return rows.Select(row => Bot.Pack(row.revision, row.mode)).ToArray();
        }

        private static int Classify(bool owner = true, bool sender = true, bool confirmed = true, bool row = true, int desired = Bot.ModeMove, int baseRequest = 2,
            int request = 2, bool settled = true, int baseRevision = 5, int revision = 5, int mode = Bot.ModeNone)
        {
            return Bot.ClassifyRequest(owner, sender, confirmed, row, desired, baseRequest, request, settled, baseRevision, Bot.Pack(revision, mode));
        }

        [Test]
        public void 同期するのはManual同期の整数の配列1本だけ()
        {
            Assert.That(typeof(Bot).GetCustomAttribute<UdonBehaviourSyncModeAttribute>().behaviourSyncMode, Is.EqualTo(BehaviourSyncMode.Manual));
            FieldInfo[] synced = typeof(Bot).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(field => field.GetCustomAttribute<UdonSyncedAttribute>() != null).ToArray();
            Assert.That(synced.Select(field => field.Name), Is.EqualTo(new[] { nameof(Bot.syncEntries) }));
            Assert.That(synced[0].FieldType, Is.EqualTo(typeof(int[])));
        }

        [Test]
        public void ネットワークから呼べる入口は変更の要求だけで引数は4つの整数()
        {
            MethodInfo[] methods = typeof(Bot).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            Assert.That(methods.Where(m => m.GetCustomAttribute<NetworkCallableAttribute>() != null).Select(m => m.Name), Is.EqualTo(new[] { nameof(Bot.ReceiveModeRequest) }));

            // 名前が下線で始まらない公開の関数は、属性がなくてもネットワークから呼べる。
            Assert.That(methods.Where(m => m.GetBaseDefinition() == m && !m.Name.StartsWith("_")).Select(m => m.Name), Is.EqualTo(new[] { nameof(Bot.ReceiveModeRequest) }));
            Assert.That(typeof(Bot).GetMethod(nameof(Bot.ReceiveModeRequest)).GetParameters().Select(p => p.ParameterType), Is.EqualTo(Enumerable.Repeat(typeof(int), 4)));
        }

        [Test]
        public void 全モードと改訂0と1と上限を格納して元に戻せる()
        {
            Assert.That(Bot.MaxRevision, Is.EqualTo(536870911));
            foreach (int revision in new[] { 0, 1, Bot.MaxRevision })
            {
                for (int mode = 0; mode < Bot.ModeCount; mode++)
                {
                    int entry = Bot.Pack(revision, mode);
                    Assert.That(entry, Is.GreaterThanOrEqualTo(0));
                    Assert.That(Bot.RevisionOf(entry), Is.EqualTo(revision));
                    Assert.That(Bot.ModeOf(entry), Is.EqualTo(mode));
                    Assert.That(entry & 3, Is.EqualTo(mode), "モードは下位 2 ビット");
                    Assert.That(entry >> 2, Is.EqualTo(revision), "改訂は残りの 29 ビット");
                }
            }

            Assert.That(Bot.Pack(Bot.MaxRevision, Bot.ModeReserved), Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void 負の値と予約値と改訂0のなし以外は格納値として使わない()
        {
            Assert.That(Bot.IsValidEntry(Bot.Pack(0, Bot.ModeNone)), Is.True);
            Assert.That(Bot.IsValidEntry(Bot.Pack(0, Bot.ModeMove)), Is.False, "改訂 0 の移動");
            Assert.That(Bot.IsValidEntry(Bot.Pack(0, Bot.ModeAttack)), Is.False, "改訂 0 の攻撃");
            foreach (int revision in new[] { 1, Bot.MaxRevision })
            {
                Assert.That(Bot.IsValidEntry(Bot.Pack(revision, Bot.ModeNone)), Is.True);
                Assert.That(Bot.IsValidEntry(Bot.Pack(revision, Bot.ModeMove)), Is.True);
                Assert.That(Bot.IsValidEntry(Bot.Pack(revision, Bot.ModeAttack)), Is.True);
                Assert.That(Bot.IsValidEntry(Bot.Pack(revision, Bot.ModeReserved)), Is.False, "予約値");
            }

            Assert.That(Bot.IsValidEntry(Bot.Unpublished), Is.False, "未公開の印");
            Assert.That(Bot.IsValidEntry(int.MinValue), Is.False);
        }

        [Test]
        public void 受けた配列は1行でも使えない値か長さが違えば全体を使わない()
        {
            int[] known = Entries((1, 1), (2, 2));
            foreach (int bad in new[] { -1, int.MinValue, Bot.Pack(3, Bot.ModeReserved), Bot.Pack(0, Bot.ModeMove) })
            {
                Assert.That(Bot.CompareEntries(new[] { Bot.Pack(9, 1), bad }, known, true), Is.EqualTo(Bot.EntriesInvalid), "後ろの行が " + bad);
                Assert.That(Bot.CompareEntries(new[] { bad, Bot.Pack(9, 1) }, known, true), Is.EqualTo(Bot.EntriesInvalid), "前の行が " + bad);
                Assert.That(Bot.CompareEntries(new[] { bad, Bot.Pack(9, 1) }, new int[2], false), Is.EqualTo(Bot.EntriesInvalid), "初めて受けた配列");
            }

            Assert.That(Bot.CompareEntries(null, known, true), Is.EqualTo(Bot.EntriesInvalid));
            Assert.That(Bot.CompareEntries(new int[0], new int[0], false), Is.EqualTo(Bot.EntriesInvalid));
            Assert.That(Bot.CompareEntries(Entries((1, 1)), known, true), Is.EqualTo(Bot.EntriesInvalid), "短い");
            Assert.That(Bot.CompareEntries(Entries((1, 1), (2, 2), (0, 0)), known, true), Is.EqualTo(Bot.EntriesInvalid), "長い");
        }

        [Test]
        public void 受けた配列は新しい行だけがあれば新しく古い行だけがあれば古く同じ改訂の違う値や新旧の混在は食い違い()
        {
            int[] known = Entries((3, 1), (5, 2));
            Assert.That(Bot.CompareEntries(Entries((3, 1), (5, 2)), known, true), Is.EqualTo(Bot.EntriesSame));
            Assert.That(Bot.CompareEntries(Entries((3, 1), (7, 0)), known, true), Is.EqualTo(Bot.EntriesNewer));
            Assert.That(Bot.CompareEntries(Entries((3, 1), (4, 2)), known, true), Is.EqualTo(Bot.EntriesStale), "1 行だけ古い");
            Assert.That(Bot.CompareEntries(Entries((3, 2), (5, 2)), known, true), Is.EqualTo(Bot.EntriesConflict), "同じ改訂で違う値");
            Assert.That(Bot.CompareEntries(Entries((3, 2), (6, 2)), known, true), Is.EqualTo(Bot.EntriesConflict), "食い違いと新しい行");
            Assert.That(Bot.CompareEntries(Entries((4, 2), (4, 2)), known, true), Is.EqualTo(Bot.EntriesConflict), "新しい行と古い行");
            Assert.That(Bot.CompareEntries(Entries((0, 0), (0, 0)), new int[2], false), Is.EqualTo(Bot.EntriesNewer), "知っている値がなければ、全車なしでも新しい");
        }

        [Test]
        public void 要求は所有から順に確かめ最初に外れた理由を返す()
        {
            Assert.That(Classify(), Is.EqualTo(Bot.RequestUse));
            Assert.That(Classify(owner: false, sender: false), Is.EqualTo(Bot.RequestNotOwner));
            Assert.That(Classify(sender: false, confirmed: false), Is.EqualTo(Bot.RequestWrongSender));
            Assert.That(Classify(confirmed: false, row: false), Is.EqualTo(Bot.RequestNotConfirmed));
            Assert.That(Classify(row: false, desired: Bot.ModeReserved), Is.EqualTo(Bot.RequestBadRow));
            Assert.That(Classify(desired: Bot.ModeReserved, baseRequest: 1), Is.EqualTo(Bot.RequestBadMode));
            Assert.That(Classify(desired: -1), Is.EqualTo(Bot.RequestBadMode));
            Assert.That(Classify(baseRequest: 1, settled: false), Is.EqualTo(Bot.RequestOtherReset), "前の R の要求");
            Assert.That(Classify(baseRequest: 3), Is.EqualTo(Bot.RequestOtherReset), "受付の知らない R の要求");
            Assert.That(Classify(baseRequest: -1, request: -1), Is.EqualTo(Bot.RequestOtherReset), "どちらも R を知らない");
            Assert.That(Classify(settled: false, baseRevision: 4), Is.EqualTo(Bot.RequestResetInProgress));
            Assert.That(Classify(baseRevision: 4), Is.EqualTo(Bot.RequestOtherRevision), "古い改訂");
            Assert.That(Classify(baseRevision: 6), Is.EqualTo(Bot.RequestOtherRevision), "受付の知らない改訂");
            Assert.That(Classify(desired: Bot.ModeNone, baseRevision: 4), Is.EqualTo(Bot.RequestOtherRevision), "古い改訂は同値でも");
            Assert.That(Classify(desired: Bot.ModeNone), Is.EqualTo(Bot.RequestSame));
        }

        [Test]
        public void 上限の1つ前の改訂までは変更でき上限では同値だけを認めて変更を断る()
        {
            int last = Bot.MaxRevision - 1;
            Assert.That(Classify(baseRevision: last, revision: last), Is.EqualTo(Bot.RequestUse));
            Assert.That(Classify(baseRevision: Bot.MaxRevision, revision: Bot.MaxRevision), Is.EqualTo(Bot.RequestLimit));
            Assert.That(Classify(desired: Bot.ModeNone, baseRevision: Bot.MaxRevision, revision: Bot.MaxRevision), Is.EqualTo(Bot.RequestSame));
        }

        [Test]
        public void 押した要求は確定値の改訂が進むと希望と同じかで決まり3秒を過ぎると未確認になる()
        {
            Assert.That(Bot.ResolvePending(Bot.PendingRequested, 2, 1, Bot.Pack(2, 0)), Is.EqualTo(Bot.PendingRequested), "改訂が進んでいない");
            Assert.That(Bot.ResolvePending(Bot.PendingRequested, 2, 1, Bot.Pack(3, 1)), Is.EqualTo(Bot.PendingApplied));
            Assert.That(Bot.ResolvePending(Bot.PendingRequested, 2, 1, Bot.Pack(3, 2)), Is.EqualTo(Bot.PendingOther));
            Assert.That(Bot.ResolvePending(Bot.PendingNone, 0, 0, Bot.Pack(3, 0)), Is.EqualTo(Bot.PendingNone), "押していない");
            Assert.That(Bot.ResolvePending(Bot.PendingApplied, 2, 1, Bot.Pack(4, 2)), Is.EqualTo(Bot.PendingApplied), "決まった後の別の変更");

            Assert.That(Bot.DisplayedPending(Bot.PendingRequested, Bot.PendingTimeout - 0.01f), Is.EqualTo(Bot.PendingRequested));
            Assert.That(Bot.DisplayedPending(Bot.PendingRequested, Bot.PendingTimeout), Is.EqualTo(Bot.PendingUnconfirmed));
            Assert.That(Bot.DisplayedPending(Bot.PendingApplied, 100f), Is.EqualTo(Bot.PendingApplied));
        }
    }
}
