using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Driver = Yakimannzyuu.YakimaTank.YakimaTankBotDriver;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Bot の操作資格の、車両ごとの条件（#6 の B1）と、巡回の計算（B2）と、照準の計算（B3）。全車の完了と登録の有無は PlayMode で確かめる。</summary>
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

        [Test]
        public void 敵は両方の陣営が分かっていて違うときだけ()
        {
            Assert.That(Driver.IsEnemy(Bot.TeamA, Bot.TeamB), Is.True);
            Assert.That(Driver.IsEnemy(Bot.TeamB, Bot.TeamA), Is.True);
            Assert.That(Driver.IsEnemy(Bot.TeamA, Bot.TeamA), Is.False);
            Assert.That(Driver.IsEnemy(Bot.TeamUnknown, Bot.TeamB), Is.False);
            Assert.That(Driver.IsEnemy(Bot.TeamA, Bot.TeamUnknown), Is.False);
        }

        [Test]
        public void 候補は近い順で同じ距離なら番号の順に並べ狙えない車両を飛ばす()
        {
            var ranges = new[] { -1f, 30f, 10f, 30f, -1f, 0f };
            Assert.That(new[] { 0, 1, 2, 3, 4 }.Select(rank => Driver.RankedCandidate(ranges, rank)), Is.EqualTo(new[] { 5, 2, 1, 3, Driver.NoTarget }));
            Assert.That(Driver.RankedCandidate(new[] { -1f }, 0), Is.EqualTo(Driver.NoTarget));
        }

        [Test]
        public void 狙う距離は上限と砲弾の届く距離の短い方()
        {
            Assert.That(Driver.AttackRange(200f, 3f), Is.EqualTo(Driver.AttackDistance));
            Assert.That(Driver.AttackRange(20f, 2f), Is.EqualTo(40f));
        }

        [TestCase(0f, 0f, 1f, 0f, 0f)]
        [TestCase(1f, 0f, 1f, 45f, 0f)]
        [TestCase(-1f, 0f, 0f, -90f, 0f)]
        [TestCase(0f, 1f, 1f, 0f, 45f)]
        [TestCase(0f, -1f, -1f, 180f, -45f)]
        public void 狙う角度は傾いた車体から見て右と上が正(float x, float y, float z, float yaw, float pitch)
        {
            Quaternion body = Quaternion.Euler(12f, 70f, -8f);
            Vector2 angles = Driver.AimAngles(body, body * new Vector3(x, y, z));
            Assert.That(Mathf.DeltaAngle(angles.x, yaw), Is.EqualTo(0f).Within(0.01f));
            Assert.That(angles.y, Is.EqualTo(pitch).Within(0.01f));
        }

        [TestCase(0f)]
        [TestCase(8f)]
        [TestCase(-10f)]
        public void 狙う点へ撃った砲弾は動く目標の中心の近くを通る(float speed)
        {
            var origin = new Vector3(3f, 2f, -4f);
            const float barrelLength = 4f;
            var target = new Vector3(20f, 1f, 45f);
            Vector3 velocity = new Vector3(1f, 0f, 0.3f).normalized * speed;
            Vector3 direction = (Driver.LeadPoint(origin, barrelLength, target, velocity, 200f, 9.81f) - origin).normalized;
            Vector3 muzzle = origin + direction * barrelLength;
            float nearest = float.MaxValue;
            for (float time = 0f; time < 0.5f; time += 0.0005f)
            {
                nearest = Mathf.Min(nearest, Vector3.Distance(YakimaTankWeaponSync.ShellPosition(muzzle, direction * 200f, 9.81f, time), target + velocity * time));
            }

            Assert.That(nearest, Is.LessThan(0.15f));
        }

        [Test]
        public void 狙いは左右と上下の両方が許す幅に入ったときだけ合い左右は180度をまたいでも測る()
        {
            Assert.That(Driver.IsAimed(179f, 1f, -179.5f, 0f), Is.True);
            Assert.That(Driver.IsAimed(0f, 0f, 2.1f, 0f), Is.False);
            Assert.That(Driver.IsAimed(0f, 0f, 0f, -2.1f), Is.False);
        }

        [Test]
        public void 照準のずれは同じ車両の同じ順なら同じで幅に収まり左右と上下の両側へ散る()
        {
            Vector2[] all = Enumerable.Range(0, 6).SelectMany(slot => Enumerable.Range(0, 200).Select(shot => Driver.SpreadOf(slot, shot))).ToArray();
            Assert.That(all.All(s => Mathf.Abs(s.x) <= Driver.SpreadYaw && Mathf.Abs(s.y) <= Driver.SpreadPitch), Is.True, "幅を超えた");
            Assert.That(Driver.SpreadOf(2, 7), Is.EqualTo(Driver.SpreadOf(2, 7)));
            Assert.That(Driver.SpreadOf(2, 8), Is.Not.EqualTo(Driver.SpreadOf(2, 7)));
            Assert.That(Mathf.Abs(all.Average(s => s.x)), Is.LessThan(0.15f), "左右のどちらかへ寄った");
            Assert.That(Mathf.Abs(all.Average(s => s.y)), Is.LessThan(0.15f), "上下のどちらかへ寄った");
            Vector2 late = Driver.SpreadOf(63, int.MaxValue);
            Assert.That(Mathf.Abs(late.x) <= Driver.SpreadYaw && Mathf.Abs(late.y) <= Driver.SpreadPitch, Is.True, "大きい番号");
        }

        [Test]
        public void 弾の線の近くは目標までの間だけで着弾までに横切る車両も数える()
        {
            bool Near(Vector3 center, Vector3 velocity) => Driver.IsNearLine(Vector3.zero, Vector3.forward, 50f, center, velocity, 100f, 10f, 3f);
            Assert.That(Driver.IsNearLine(Vector3.zero, Vector3.forward, 50f, new Vector3(0f, -5f, 50f), Vector3.zero, 50f, 10f, 3f), Is.True, "落ちた弾が下の車両に当たる");
            Assert.That(Near(new Vector3(2f, 0f, 20f), Vector3.zero), Is.True);
            Assert.That(Near(new Vector3(5f, 0f, 20f), Vector3.zero), Is.False);
            Assert.That(Near(new Vector3(5f, 0f, 40f), Vector3.left * 10f), Is.True, "着弾までに線へ入る");
            Assert.That(Near(new Vector3(0f, 0f, 60f), Vector3.zero), Is.False, "目標の先");
            Assert.That(Near(new Vector3(0f, 0f, -10f), Vector3.zero), Is.False, "後ろ");
        }
    }
}
