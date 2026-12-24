using System.Reflection;
using NUnit.Framework;
using UdonSharp;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Button = Yakimannzyuu.YakimaTank.YakimaTankBotModeButton;
using Driver = Yakimannzyuu.YakimaTank.YakimaTankBotDriver;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;
using Row = Yakimannzyuu.YakimaTank.YakimaTankBotPanelRow;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Bot の行とボタンの、状態から表示への計算（#6 P1-3）。</summary>
    public class YakimaTankBotPanelStateTests
    {
        [Test]
        public void 行とボタンは同期せず設定だけがManual同期()
        {
            Assert.That(typeof(Bot).GetCustomAttribute<UdonBehaviourSyncModeAttribute>().behaviourSyncMode, Is.EqualTo(BehaviourSyncMode.Manual));
            foreach (System.Type type in new[] { typeof(Row), typeof(Button) })
            {
                Assert.That(type.GetCustomAttribute<UdonBehaviourSyncModeAttribute>().behaviourSyncMode, Is.EqualTo(BehaviourSyncMode.None), type.Name);
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    Assert.That(field.GetCustomAttribute<UdonSyncedAttribute>(), Is.Null, type.Name + "." + field.Name);
                }
            }
        }

        [Test]
        public void 行とボタンは自分では更新を始めない()
        {
            foreach (System.Type type in new[] { typeof(Row), typeof(Button) })
            {
                foreach (string name in new[] { "Update", "LateUpdate", "FixedUpdate", "PostLateUpdate" })
                {
                    Assert.That(type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly), Is.Null, type.Name + "." + name);
                }
            }
        }

        [Test]
        public void HPは確定するまで仮の値を出さずHP0は破壊と復活待ちとして出す()
        {
            Assert.That(Row.HealthText(false, true, 80, 100), Is.EqualTo("HP —・設定不備"));
            Assert.That(Row.HealthText(true, false, 100, 100), Is.EqualTo("HP —・同期待ち"));
            Assert.That(Row.HealthText(true, true, 80, 100), Is.EqualTo("HP 80/100・稼働"));
            Assert.That(Row.HealthText(true, true, 0, 100), Is.EqualTo("HP 0/100・破壊・復活待ち"));
        }

        [Test]
        public void 操縦は座席と運転手の片方だけなら乗車待ちで両方そろうと手動になり空席だけが設定を出す()
        {
            Assert.That(Row.ControlStateOf(false, true, true), Is.EqualTo(Row.ControlWaitingSync));
            Assert.That(Row.ControlStateOf(true, true, false), Is.EqualTo(Row.ControlBoarding), "入座の通知が先");
            Assert.That(Row.ControlStateOf(true, false, true), Is.EqualTo(Row.ControlBoarding), "運転手の番号が先");
            Assert.That(Row.ControlStateOf(true, true, true), Is.EqualTo(Row.ControlManual));
            Assert.That(Row.ControlStateOf(true, false, false), Is.EqualTo(Row.ControlVacant));

            foreach (int mode in new[] { Bot.Unknown, Bot.ModeNone, Bot.ModeMove, Bot.ModeAttack })
            {
                Assert.That(Row.ControlText(Row.ControlMisconfigured, mode, Driver.HoldNone), Is.EqualTo("設定不備"));
                Assert.That(Row.ControlText(Row.ControlWaitingSync, mode, Driver.HoldNone), Is.EqualTo("同期待ち"));
                Assert.That(Row.ControlText(Row.ControlManual, mode, Driver.HoldNone), Is.EqualTo("手動"));
                Assert.That(Row.ControlText(Row.ControlBoarding, mode, Driver.HoldNone), Is.EqualTo("乗車待ち"));
            }

            Assert.That(Row.ControlText(Row.ControlVacant, Bot.Unknown, Driver.HoldNone), Is.EqualTo("空席"), "知らない設定を「なし」と同じにした");
            Assert.That(Row.ControlText(Row.ControlVacant, Bot.ModeNone, Driver.HoldNone), Is.EqualTo("停止"));
            Assert.That(Row.ControlText(Row.ControlVacant, Bot.ModeMove, Driver.HoldNone), Is.EqualTo("走行中"));
            Assert.That(Row.ControlText(Row.ControlVacant, Bot.ModeAttack, Driver.HoldNone), Is.EqualTo("走行中・攻撃なし"), "攻撃すると読める文字にした");
        }

        [TestCase(Driver.HoldMisconfigured, "設定不備")]
        [TestCase(Driver.HoldOccupied, "乗車待ち")]
        [TestCase(Driver.HoldBoarding, "乗車待ち")]
        [TestCase(Driver.HoldSplitOwnership, "保留・所有待ち")]
        [TestCase(Driver.HoldUnconfirmedState, "保留・同期待ち")]
        [TestCase(Driver.HoldDestroyed, "保留・復活待ち")]
        [TestCase(Driver.HoldSettings, "保留・設定待ち")]
        [TestCase(Driver.HoldReset, "保留・リセット")]
        [TestCase(Driver.HoldNoRoute, "保留・経路なし")]
        public void 空席でモードを選んだ車両が走れない間は保留の理由を欄の幅に入る長さで出す(int hold, string expected)
        {
            foreach (int mode in new[] { Bot.ModeMove, Bot.ModeAttack })
            {
                string text = Row.ControlText(Row.ControlVacant, mode, hold);
                Assert.That(text, Is.EqualTo(expected));
                Assert.That(text.Length, Is.LessThanOrEqualTo(8));
            }
        }

        [TestCase(Bot.HoldMisconfigured, "設定不備・変更不可")]
        [TestCase(Bot.HoldBadRow, "設定不備・変更不可")]
        [TestCase(Bot.HoldWaitingSync, "同期待ち・変更不可")]
        [TestCase(Bot.HoldWaitingPublish, "公開待ち・変更不可")]
        [TestCase(Bot.HoldHandover, "引継ぎ確認中・変更不可")]
        [TestCase(Bot.HoldPending, "要求中")]
        [TestCase(Bot.HoldRevisionLimit, "変更回数の上限・変更不可")]
        public void 変更できない間はその理由を出し最後の押下の結果より優先する(int hold, string expected)
        {
            foreach (int pending in new[] { Bot.PendingNone, Bot.PendingApplied, Bot.PendingUnconfirmed })
            {
                Assert.That(Row.RequestText(hold, Reset.HoldNone, pending, 0, 6), Is.EqualTo(expected));
            }
        }

        [TestCase(Reset.HoldResetInProgress, "リセット中 2/6・変更不可")]
        [TestCase(Reset.HoldNewerRegion, "リセット中 2/6・変更不可")]
        [TestCase(Reset.HoldUnknownRequest, "同期待ち・変更不可")]
        [TestCase(Reset.HoldUnknownState, "同期待ち・変更不可")]
        [TestCase(Reset.HoldUnverifiedOwner, "引継ぎ確認中・変更不可")]
        [TestCase(Reset.HoldMissingRegistry, "設定不備・変更不可")]
        [TestCase(Reset.HoldMissingTarget, "設定不備・変更不可")]
        public void 全車の完了を待つ間は進んだ台数か待つ理由を出す(int resetHold, string expected)
        {
            Assert.That(Row.RequestText(Bot.HoldReset, resetHold, Bot.PendingNone, 2, 6), Is.EqualTo(expected));
        }

        [TestCase(Bot.PendingNone, "変更できます")]
        [TestCase(Bot.PendingApplied, "反映済み")]
        [TestCase(Bot.PendingOther, "別の変更を反映")]
        [TestCase(Bot.PendingUnconfirmed, "未確認・押し直せます")]
        public void 変更できる間は最後の押下の結果を出す(int pending, string expected)
        {
            Assert.That(Row.RequestText(Bot.HoldNone, Reset.HoldNone, pending, 0, 6), Is.EqualTo(expected));
        }

        [Test]
        public void 行の見出しは渡されたチームと枠と番号と名前を出し未知のチームを推測しない()
        {
            Assert.That(Row.IdentityText(Bot.TeamA, "A2", 1, "Tank"), Is.EqualTo("A軍 A2｜02・Tank"));
            Assert.That(Row.IdentityText(Bot.TeamB, "A2", 9, "Tank"), Is.EqualTo("B軍 A2｜10・Tank"), "枠の名前からチームを決めた");
            Assert.That(Row.IdentityText(Bot.TeamUnknown, "A1", 0, "Tank"), Does.StartWith("未割当"));
        }

        [Test]
        public void ボタンは確定したモードだけを選択にし要求中は別の面と文字にする()
        {
            Assert.That(Button.FaceOf(Bot.ModeMove, Bot.ModeMove, Bot.Unknown), Is.EqualTo(Button.FaceSelected));
            Assert.That(Button.FaceOf(Bot.ModeMove, Bot.ModeMove, Bot.ModeMove), Is.EqualTo(Button.FaceSelected), "確定が先");
            Assert.That(Button.FaceOf(Bot.ModeAttack, Bot.ModeMove, Bot.ModeAttack), Is.EqualTo(Button.FacePending));
            Assert.That(Button.FaceOf(Bot.ModeNone, Bot.ModeMove, Bot.ModeAttack), Is.EqualTo(Button.FaceNormal));
            Assert.That(Button.FaceOf(Bot.ModeNone, Bot.Unknown, Bot.Unknown), Is.EqualTo(Button.FaceNormal), "知らない設定で「なし」を選択にした");

            Assert.That(Button.LabelText(Bot.ModeNone, Button.FaceNormal), Is.EqualTo("なし"));
            Assert.That(Button.LabelText(Bot.ModeMove, Button.FaceNormal), Is.EqualTo("移動だけ"));
            Assert.That(Button.LabelText(Bot.ModeAttack, Button.FaceNormal), Is.EqualTo("攻撃もする"));
            Assert.That(Button.LabelText(Bot.ModeMove, Button.FaceSelected), Does.StartWith("移動だけ").And.Contain("選択中"));
            Assert.That(Button.LabelText(Bot.ModeMove, Button.FacePending), Does.StartWith("移動だけ").And.Contain("要求中"));
        }
    }
}
