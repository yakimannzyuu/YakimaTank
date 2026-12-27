using NUnit.Framework;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Driver = Yakimannzyuu.YakimaTank.YakimaTankBotDriver;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Bot の操作資格の、車両ごとの条件（#6 の B1）。全車の完了と登録の有無は PlayMode で確かめる。</summary>
    public class YakimaTankBotDriverTests
    {
        [TestCase(Bot.ModeMove)]
        [TestCase(Bot.ModeAttack)]
        public void 空席で車体と武器を持ち基準とHPと設定がそろい移動か攻撃を選んでいれば保留しない(int mode)
        {
            Assert.That(Driver.HoldReasonOf(false, false, true, true, true, 1, true, mode), Is.EqualTo(Driver.HoldNone));
        }

        [TestCase(true, true, true, true, true, 100, true, Bot.ModeMove, Driver.HoldOccupied)]
        [TestCase(true, false, true, true, true, 100, true, Bot.ModeMove, Driver.HoldBoarding)]
        [TestCase(false, true, true, true, true, 100, true, Bot.ModeMove, Driver.HoldBoarding)]
        [TestCase(false, false, false, true, true, 100, true, Bot.ModeMove, Driver.HoldNotOwner)]
        [TestCase(false, false, true, false, true, 100, true, Bot.ModeMove, Driver.HoldSplitOwnership)]
        [TestCase(false, false, true, true, false, 100, true, Bot.ModeMove, Driver.HoldUnconfirmedState)]
        [TestCase(false, false, true, true, true, 0, true, Bot.ModeMove, Driver.HoldDestroyed)]
        [TestCase(false, false, true, true, true, 100, false, Bot.ModeMove, Driver.HoldSettings)]
        [TestCase(false, false, true, true, true, 100, true, Bot.ModeNone, Driver.HoldModeNone)]
        [TestCase(false, false, true, true, true, 100, true, Bot.ModeReserved, Driver.HoldModeNone)]
        [TestCase(false, false, true, true, true, 100, true, Bot.Unknown, Driver.HoldModeNone)]
        public void 条件が1つ欠けるとその理由で保留する(bool seated, bool driven, bool ownsBody, bool ownsWeapon, bool confirmed, int health, bool settings,
            int mode, int expected)
        {
            Assert.That(Driver.HoldReasonOf(seated, driven, ownsBody, ownsWeapon, confirmed, health, settings, mode), Is.EqualTo(expected));
        }

        [Test]
        public void 欠けた条件が重なると空席と所有と基準とHPと設定とモードの順に先の理由を出す()
        {
            Assert.That(Driver.HoldReasonOf(true, true, false, false, false, 0, false, Bot.ModeNone), Is.EqualTo(Driver.HoldOccupied));
            Assert.That(Driver.HoldReasonOf(false, false, false, false, false, 0, false, Bot.ModeNone), Is.EqualTo(Driver.HoldNotOwner));
            Assert.That(Driver.HoldReasonOf(false, false, true, false, false, 0, false, Bot.ModeNone), Is.EqualTo(Driver.HoldSplitOwnership));
            Assert.That(Driver.HoldReasonOf(false, false, true, true, false, 0, false, Bot.ModeNone), Is.EqualTo(Driver.HoldUnconfirmedState), "仮の HP で破壊と決めた");
            Assert.That(Driver.HoldReasonOf(false, false, true, true, true, 0, false, Bot.ModeNone), Is.EqualTo(Driver.HoldDestroyed));
            Assert.That(Driver.HoldReasonOf(false, false, true, true, true, 1, false, Bot.ModeNone), Is.EqualTo(Driver.HoldSettings));
        }
    }
}
