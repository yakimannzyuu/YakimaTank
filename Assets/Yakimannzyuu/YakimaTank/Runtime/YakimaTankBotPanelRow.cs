using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDKBase;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 管理パネルの、車両 1 台分の行（#6 SPEC §4）。生存・操縦・設定の変更の状態を、互いに混ぜずに別々の欄へ出す。
    /// 車両は持たず、毎回 <see cref="settings"/> の一覧の <see cref="vehicleIndex"/> 番から引く。持つと、出し直した後も前の車両の HP と運転手を出し続けるため。
    /// 自分では更新を始めない。パネル全体の更新（<see cref="YakimaTankBotModeSettings._RefreshPanel"/>）から呼ばれ、全車の完了の判定もそこで 1 回だけ数えた値を使う。
    /// 文字は静的な関数で決めて EditMode で確かめる。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankBotPanelRow : UdonSharpBehaviour
    {
        // 操縦の状態（ControlStateOf）。
        public const int ControlMisconfigured = 0;
        public const int ControlWaitingSync = 1;
        public const int ControlManual = 2;

        /// <summary>座席の通知と同期した運転手の、片方だけが届いた。どちらが先でも、空席の表示には戻さない。</summary>
        public const int ControlBoarding = 3;

        public const int ControlVacant = 4;

        [Header("生成時に入れる参照")]
        public YakimaTankBotModeSettings settings;

        /// <summary>シーンの車両の一覧の番号。設定の行の番号と同じ。</summary>
        public int vehicleIndex;

        public Text identityText;
        public Text healthText;
        public Text controlText;
        public Text requestText;
        public YakimaTankBotModeButton[] buttons = new YakimaTankBotModeButton[0];

        [Header("状態（実行中に変わる）")]
        public string shownIdentity = "";
        public string shownHealth = "";
        public string shownControl = "";
        public string shownRequest = "";

        /// <summary>選択の枠を出すモード（確定値）。知らなければ Unknown。</summary>
        public int displayMode = YakimaTankBotModeSettings.Unknown;

        /// <summary>この端末で押して、結果を待っているモード。なければ Unknown。</summary>
        public int displayPendingMode = YakimaTankBotModeSettings.Unknown;

        /// <summary>文字を書き換えた数。変わらない間は増えない。</summary>
        public int displayWrites;

        /// <summary>この行の車両。一覧が受付の一覧と違うか、番号の車両がなければ null（番号だけが合う別の車両を出さない）。</summary>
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

            return vehicles[vehicleIndex];
        }

        /// <summary>行の表示を作り直し、変わった欄だけを書く。</summary>
        public void _RefreshRow()
        {
            if (!Utilities.IsValid(settings))
            {
                return;
            }

            YakimaTankVehicleSync sync = _ResolveVehicle();
            bool ready = Utilities.IsValid(sync) && Utilities.IsValid(sync.seat) && Utilities.IsValid(sync.vehicle) && Utilities.IsValid(sync.vehicle.life);
            string health = HealthText(ready, false, 0, 0);
            int control = ControlMisconfigured;
            if (ready)
            {
                YakimaTankLife life = sync.vehicle.life;
                health = HealthText(true, life._HasConfirmedState(), life.health, life._GetMaxHealthPoints());
                control = ControlStateOf(sync._HasConfirmedState(), sync.seat.occupantId != YakimaTankSeat.NoPlayer, sync._HasDriver());
            }

            displayMode = settings._GetConfirmedMode(vehicleIndex);
            int pending = settings._GetPendingState(vehicleIndex);
            if (pending == YakimaTankBotModeSettings.PendingApplied && settings.pendingModes[vehicleIndex] != displayMode)
            {
                // 反映された後に、ほかの人が変えた。「反映済み」のままだと、今の選択が自分の押した物に見える。
                pending = YakimaTankBotModeSettings.PendingOther;
            }

            displayPendingMode = pending ==YakimaTankBotModeSettings.PendingRequested ? settings.pendingModes[vehicleIndex] : YakimaTankBotModeSettings.Unknown;
            int hold = ready ? settings._GetPanelHoldReason(vehicleIndex) : YakimaTankBotModeSettings.HoldMisconfigured;

            string identity = _Identity();
            if (identity != shownIdentity)
            {
                shownIdentity = identity;
                _Write(identityText, identity);
            }

            if (health != shownHealth)
            {
                shownHealth = health;
                _Write(healthText, health);
            }

            int driverHold = YakimaTankBotDriver.HoldMisconfigured;
            if (control == ControlVacant && Utilities.IsValid(sync.vehicle.botDriver))
            {
                driverHold = sync.vehicle.botDriver._GetDisplayHold();
            }

            string controlLabel = ControlText(control, displayMode, driverHold);
            if (controlLabel != shownControl)
            {
                shownControl = controlLabel;
                _Write(controlText, controlLabel);
            }

            string request = RequestText(hold, settings.panelResetHold, pending, settings.panelApplied, settings.panelTotal);
            if (request != shownRequest)
            {
                shownRequest = request;
                _Write(requestText, request);
            }

            for (int index = 0; index < buttons.Length; index++)
            {
                if (Utilities.IsValid(buttons[index]))
                {
                    buttons[index]._RefreshFace();
                }
            }
        }

        private void _Write(Text target, string value)
        {
            displayWrites++;
            if (Utilities.IsValid(target))
            {
                target.text = value;
            }
        }

        private string _Identity()
        {
            if (vehicleIndex < 0 || vehicleIndex >= settings.slotNames.Length || vehicleIndex >= settings.teamIds.Length
                || vehicleIndex >= settings.displayNames.Length)
            {
                return IdentityText(YakimaTankBotModeSettings.TeamUnknown, "", vehicleIndex, "");
            }

            return IdentityText(settings.teamIds[vehicleIndex], settings.slotNames[vehicleIndex], vehicleIndex, settings.displayNames[vehicleIndex]);
        }

        /// <summary>ボタンが呼ぶ。表示の後に状態が変わっていることがあるので、資格は設定の側が今の状態で確かめ直す。要求を始めたら true。</summary>
        public bool _RequestMode(int pressedMode)
        {
            return Utilities.IsValid(_ResolveVehicle()) && settings._RequestMode(vehicleIndex, pressedMode);
        }

        // ---- 計算（EditMode で確かめる） ----

        public static string IdentityText(int teamId, string slotName, int index, string displayName)
        {
            string team = "未割当";
            if (teamId == YakimaTankBotModeSettings.TeamA)
            {
                team = "A軍";
            }
            else if (teamId == YakimaTankBotModeSettings.TeamB)
            {
                team = "B軍";
            }

            return team + " " + slotName + "｜" + (index + 1).ToString("00") + "・" + displayName;
        }

        /// <summary>基準が未確定の間は、仮の最大 HP が入っていても出さない。HP 0 は確定した値。</summary>
        public static string HealthText(bool ready, bool confirmed, int health, int maxHealth)
        {
            if (!ready)
            {
                return "HP —・設定不備";
            }

            if (!confirmed)
            {
                return "HP —・同期待ち";
            }

            return "HP " + health.ToString() + "/" + maxHealth.ToString() + (health > 0 ? "・稼働" : "・破壊・復活待ち");
        }

        public static int ControlStateOf(bool confirmed, bool seated, bool driven)
        {
            if (!confirmed)
            {
                return ControlWaitingSync;
            }

            if (seated && driven)
            {
                return ControlManual;
            }

            return seated || driven ? ControlBoarding : ControlVacant;
        }

        /// <summary>
        /// 操縦の欄。空席で Bot のモードを選んでいれば、走行中か、保留の理由（driverHold、<see cref="YakimaTankBotDriver"/> の Hold…）を出す。
        /// 「攻撃中」は敵を探して撃つ状態のことで、今狙っている敵がいるかは出さない（目標は同期しないので、ほかの人が担当する車両では分からない）。欄の幅に 1 行で入るのは全角 8 文字まで。
        /// </summary>
        public static string ControlText(int control, int mode, int driverHold)
        {
            switch (control)
            {
                case ControlMisconfigured:
                    return "設定不備";
                case ControlWaitingSync:
                    return "同期待ち";
                case ControlManual:
                    return "手動";
                case ControlBoarding:
                    return "乗車待ち";
                default:
                    break;
            }

            if (mode == YakimaTankBotModeSettings.Unknown)
            {
                return "空席";
            }

            if (mode == YakimaTankBotModeSettings.ModeNone)
            {
                return "停止";
            }

            switch (driverHold)
            {
                case YakimaTankBotDriver.HoldNone:
                    return mode == YakimaTankBotModeSettings.ModeAttack ? "走行中・攻撃中" : "走行中";
                case YakimaTankBotDriver.HoldOccupied:
                case YakimaTankBotDriver.HoldBoarding:
                    // 自分が座った直後は、行の見る座席の番号より先に Bot の部品が着席を知る。
                    return "乗車待ち";
                case YakimaTankBotDriver.HoldSplitOwnership:
                    return "保留・所有待ち";
                case YakimaTankBotDriver.HoldUnconfirmedState:
                    return "保留・同期待ち";
                case YakimaTankBotDriver.HoldDestroyed:
                    return "保留・復活待ち";
                case YakimaTankBotDriver.HoldSettings:
                    return "保留・設定待ち";
                case YakimaTankBotDriver.HoldReset:
                    return "保留・リセット";
                case YakimaTankBotDriver.HoldNoRoute:
                    return "保留・経路なし";
                default:
                    return "設定不備";
            }
        }

        /// <summary>設定の変更の欄。変更できない間は理由を出し、できる間は最後に押した要求の行方を出す。</summary>
        public static string RequestText(int hold, int resetHold, int pending, int applied, int total)
        {
            switch (hold)
            {
                case YakimaTankBotModeSettings.HoldNone:
                    break;
                case YakimaTankBotModeSettings.HoldWaitingSync:
                    return "同期待ち・変更不可";
                case YakimaTankBotModeSettings.HoldWaitingPublish:
                    return "公開待ち・変更不可";
                case YakimaTankBotModeSettings.HoldHandover:
                    return "引継ぎ確認中・変更不可";
                case YakimaTankBotModeSettings.HoldReset:
                    return ResetHoldText(resetHold, applied, total);
                case YakimaTankBotModeSettings.HoldPending:
                    return "要求中";
                case YakimaTankBotModeSettings.HoldRevisionLimit:
                    return "変更回数の上限・変更不可";
                default:
                    return "設定不備・変更不可";
            }

            switch (pending)
            {
                case YakimaTankBotModeSettings.PendingApplied:
                    return "反映済み";
                case YakimaTankBotModeSettings.PendingOther:
                    return "別の変更を反映";
                case YakimaTankBotModeSettings.PendingUnconfirmed:
                    return "未確認・押し直せます";
                default:
                    return "変更できます";
            }
        }

        /// <summary>全車の完了を認めない理由。状態を知らないだけの間は、リセット中と言わない。</summary>
        public static string ResetHoldText(int resetHold, int applied, int total)
        {
            switch (resetHold)
            {
                case YakimaTankResetController.HoldResetInProgress:
                case YakimaTankResetController.HoldNewerRegion:
                    return "リセット中 " + applied.ToString() + "/" + total.ToString() + "・変更不可";
                case YakimaTankResetController.HoldUnverifiedOwner:
                    return "引継ぎ確認中・変更不可";
                case YakimaTankResetController.HoldUnknownRequest:
                case YakimaTankResetController.HoldUnknownState:
                    return "同期待ち・変更不可";
                default:
                    return "設定不備・変更不可";
            }
        }
    }
}
