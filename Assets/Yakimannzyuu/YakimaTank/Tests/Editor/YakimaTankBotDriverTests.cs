using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Driver = Yakimannzyuu.YakimaTank.YakimaTankBotDriver;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Bot の操作資格の、車両ごとの条件（#6 の B1）と、巡回の計算（B2）。全車の完了と登録の有無は PlayMode で確かめる。</summary>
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

        [Test]
        public void 目標が右なら右へ左なら左へ操舵し高さの差は向きに入れず20度で操舵がいっぱいになる()
        {
            Assert.That(Driver.HeadingError(Vector3.forward, new Vector3(5f, 0f, 5f)), Is.EqualTo(45f).Within(0.01f));
            Assert.That(Driver.HeadingError(new Vector3(0f, 0.5f, 1f), new Vector3(-5f, 9f, 0f)), Is.EqualTo(-90f).Within(0.01f), "坂の途中");
            Assert.That(Driver.SteerFor(10f), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(Driver.SteerFor(-20f), Is.EqualTo(-1f));
            Assert.That(Driver.SteerFor(180f), Is.EqualTo(1f));
        }

        [Test]
        public void 正面の遠い点へは巡回の速さで近い点へは曲がり角の速さで向き向きがずれるほど遅く45度以上では進まない()
        {
            Assert.That(Driver.DesiredSpeed(50f, 0f, 4f), Is.EqualTo(4f).Within(1e-4f));
            Assert.That(Driver.DesiredSpeed(Driver.ArrivalRadius, 0f, 4f), Is.EqualTo(Driver.CornerSpeed).Within(1e-4f));
            Assert.That(Driver.DesiredSpeed(50f, 0f, 1f), Is.EqualTo(1f).Within(1e-4f), "遅い車両の最高速度を超えた");
            Assert.That(Driver.DesiredSpeed(Driver.ArrivalRadius, 0f, 1f), Is.EqualTo(1f).Within(1e-4f), "遅い車両の最高速度を超えた");
            Assert.That(Driver.DesiredSpeed(50f, -20f, 4f), Is.LessThan(4f).And.GreaterThan(0f));
            Assert.That(Driver.DesiredSpeed(50f, 45f, 4f), Is.EqualTo(0f));
            Assert.That(Driver.DesiredSpeed(50f, -180f, 4f), Is.EqualTo(0f));
        }

        [Test]
        public void アクセルとブレーキは同時に踏まず0から1に収まる()
        {
            for (float speed = -6f; speed <= 12f; speed += 0.25f)
            {
                float throttle = Driver.ThrottleFor(4f, speed);
                float brake = Driver.BrakeFor(4f, speed);
                Assert.That(throttle, Is.InRange(0f, 1f));
                Assert.That(brake, Is.InRange(0f, 1f));
                Assert.That(throttle * brake, Is.EqualTo(0f), $"秒速 {speed} メートル");
            }

            Assert.That(Driver.ThrottleFor(4f, 0f), Is.EqualTo(1f));
            Assert.That(Driver.BrakeFor(0f, 4f), Is.EqualTo(1f));
        }

        [Test]
        public void 点に着くと次へ進み終わりの次は周回路の始まりへ戻る()
        {
            Assert.That(new[] { 0, 1, 2, 3 }.Select(i => Driver.NextTarget(i, 2, 4)), Is.EqualTo(new[] { 1, 2, 3, 2 }));
        }

        [Test]
        public void 開始位置では先頭の点から始まり途中では今いる区間の先の点から続ける()
        {
            Vector3 start = Vector3.zero;
            var points = new[] { new Vector3(0f, 0f, 10f), new Vector3(0f, 0f, 20f), new Vector3(20f, 0f, 20f), new Vector3(20f, 0f, 40f), new Vector3(0f, 0f, 40f) };
            int Join(float x, float z) => Driver.JoinTarget(points, 1, start, new Vector3(x, 5f, z));
            Assert.That(Join(0f, 0f), Is.EqualTo(0), "開始位置");
            Assert.That(Join(1f, 15f), Is.EqualTo(1), "周回路の前");
            Assert.That(Join(10f, 21f), Is.EqualTo(2), "周回路の最初の辺");
            Assert.That(Join(21f, 30f), Is.EqualTo(3));
            Assert.That(Join(10f, 60f), Is.EqualTo(4), "経路から離れた所");
            Assert.That(Join(-1f, 30f), Is.EqualTo(1), "終わりから周回路の始まりへ戻る辺");
        }
    }
}
