using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using VRC.Udon.Common;
using Yakimannzyuu.YakimaTank.Editor;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// Bot のモードの設定の共有と変更の受付（#6 P1-2）。
    /// ClientSim は端末が 1 つで、ほかの端末への配布・送信の失敗・遅着を起こせない。ほかの人の要求は <see cref="Bot._AcceptRequest"/> に、
    /// 受ける配列は <see cref="Bot._AcceptState"/> に直接入れ、送信は VRChat と同じ順に OnPreSerialization・OnPostSerialization を呼ぶ。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private UdonBehaviour _bot;

        private int BotState => CallReturning<int>(_bot, nameof(Bot._GetSettingsState));

        private int BotSends => Read<int>(_bot, nameof(Bot.requestedCount));

        private int BotResult => Read<int>(_bot, nameof(Bot.lastRequestResult));

        /// <summary>引数のある入口を呼ぶ。名前の付き方は <see cref="AppliedExactly"/> と同じ。</summary>
        private T CallBot<T>(string method, params (string name, int value)[] arguments)
        {
            foreach ((string name, int value) in arguments)
            {
                string param = "__0_" + name + "__param";
                Assert.That(_bot.GetProgramVariableType(param), Is.Not.Null, "設定に " + param + " の変数がない");
                _bot.SetProgramVariable(param, value);
            }

            return CallReturning<T>(_bot, "__0_" + method);
        }

        private int BotMode(int index)
        {
            return CallBot<int>(nameof(Bot._GetConfirmedMode), ("modeIndex", index));
        }

        private int BotRevision(int index)
        {
            return CallBot<int>(nameof(Bot._GetConfirmedRevision), ("revisionIndex", index));
        }

        private int BotEntry(int index)
        {
            return CallBot<int>(nameof(Bot._GetConfirmedEntry), ("entryIndex", index));
        }

        private int BotPending(int index)
        {
            return CallBot<int>(nameof(Bot._GetPendingState), ("pendingIndex", index));
        }

        private int BotHold(int index)
        {
            return CallBot<int>(nameof(Bot._GetHoldReason), ("holdIndex", index));
        }

        private bool CanPressBot(int index, int mode)
        {
            return CallBot<bool>(nameof(Bot._CanRequestMode), ("checkedIndex", index), ("checkedMode", mode));
        }

        private bool PressBot(int index, int mode)
        {
            return CallBot<bool>(nameof(Bot._RequestMode), ("requestedIndex", index), ("requestedMode", mode));
        }

        /// <summary>受付へ、ほかの人の要求を入れる。request を省けば今の R。</summary>
        private int RequestBot(int player, int index, int baseRevision, int mode, int? request = null)
        {
            _bot.SetProgramVariable(nameof(Bot.incomingPlayer), player);
            _bot.SetProgramVariable(nameof(Bot.incomingIndex), index);
            _bot.SetProgramVariable(nameof(Bot.incomingRevision), baseRevision);
            _bot.SetProgramVariable(nameof(Bot.incomingRequest), request ?? RequestNumber);
            _bot.SetProgramVariable(nameof(Bot.incomingMode), mode);
            _bot.SendCustomEvent(nameof(Bot._AcceptRequest));
            return BotResult;
        }

        private static int[] BotRows(params (int revision, int mode)[] rows)
        {
            return rows.Select(row => Bot.Pack(row.revision, row.mode)).ToArray();
        }

        private void ReceiveBot(params int[] entries)
        {
            _bot.SetProgramVariable(nameof(Bot.syncEntries), entries.ToArray());
            _bot.SendCustomEvent(nameof(Bot._AcceptState));
        }

        private int[] BotArray(string name)
        {
            return Read<int[]>(_bot, name).ToArray();
        }

        private void FinishBotSend(bool success)
        {
            _bot.OnPostSerialization(new SerializationResult(success, success ? 24 : 0));
        }

        private void SendBot(bool success = true)
        {
            _bot.OnPreSerialization();
            FinishBotSend(success);
        }

        private IEnumerator GiveBot(VRCPlayerApi player)
        {
            Session.SetOwner(player, _bot.gameObject);
            yield return null;
            yield return null;
        }

        private IEnumerator SpawnBot()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(BotModePrefabPath);
            Assert.That(prefab, Is.Not.Null, "Bot の設定の Prefab がない");
            _bot = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity).GetComponent<UdonBehaviour>();
            _bot.SetProgramVariable(nameof(Bot.resetController), _reset);
            yield return null;
            yield return null;
        }

        /// <summary>車両 2 台・リセットの受付・Bot の設定を置き、最初の公開まで済ませる。全部ローカルのプレイヤーのもの。</summary>
        private IEnumerator PlaceWithBot()
        {
            yield return PlaceWithReset();
            yield return SpawnBot();
            Assert.That(BotState, Is.EqualTo(Bot.StateWaitingPublish), "初代のオーナーとして始まっていない（判定にならない）");
            SendBot();
            AssertBot("最初の公開", (0, 0), (0, 0));
        }

        /// <summary>owner のものとして、Start の前に beforeStart を済ませてから始める。</summary>
        private IEnumerator StartBotAfter(VRCPlayerApi owner, System.Action beforeStart)
        {
            if (_bot != null)
            {
                Object.Destroy(_bot.gameObject);
                yield return null;
            }

            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            _bot = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(BotModePrefabPath), holder.transform).GetComponent<UdonBehaviour>();
            UdonManager.Instance.RegisterUdonBehaviour(_bot);
            _bot.SetProgramVariable(nameof(Bot.resetController), _reset);
            Session.SetOwner(owner, _bot.gameObject);
            beforeStart();
            Assert.That(BotMode(0), Is.EqualTo(Bot.Unknown), "Start の前に確定値を出した");
            _bot.transform.SetParent(null, true);
            Object.Destroy(holder);
            yield return null;
            yield return null;
        }

        /// <summary>確定していて、確定値が rows と同じ。</summary>
        private void AssertBot(string message, params (int revision, int mode)[] rows)
        {
            Assert.That(BotState, Is.EqualTo(Bot.StateConfirmed), message + "（状態）");
            Assert.That(BotArray(nameof(Bot.acceptedEntries)), Is.EqualTo(BotRows(rows)), message + "（確定値）");
        }

        private void AssertBotHeld(int state, int hold, string message)
        {
            Assert.That(BotState, Is.EqualTo(state), message + "（状態）");
            Assert.That(CallReturning<bool>(_bot, nameof(Bot._IsSettingsConfirmed)), Is.False, message + "（確定にした）");
            Assert.That(BotHold(0), Is.EqualTo(hold), message + "（保留の理由）");
            Assert.That(PressBot(0, Bot.ModeAttack), Is.False, message + "（要求を始めた）");
        }

        [UnityTest]
        public IEnumerator 初代のオーナーは登録した台数の全車なしを1回だけ公開し公開が済むまで確定にせずその後は送らない([Values(2, 6, 7)] int count)
        {
            yield return Place(withPlayer: true);
            var vehicles = new List<GameObject> { _vehicleRoot };
            for (int index = 1; index < count; index++)
            {
                GameObject vehicle = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(25f * index, 0f, 0f), _vehicleRoot.transform.rotation);
                vehicles.Add(vehicle);
                _extraVehicles.Add(vehicle);
            }

            SpawnReset(SpawnRegistry(vehicles.ToArray()));
            yield return PhysicsSeconds(0.5f);
            AssertSettled(count, "全車（判定にならない）");
            yield return SpawnBot();

            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.EqualTo(Enumerable.Repeat(Bot.Unpublished, count)), "公開の前の同期変数");
            Assert.That(BotMode(0), Is.EqualTo(Bot.Unknown), "公開の前に「なし」を確定にした");
            AssertBotHeld(Bot.StateWaitingPublish, Bot.HoldWaitingPublish, "公開の前");
            Assert.That(BotSends, Is.EqualTo(1), "最初の公開を 1 回だけ頼まない");

            SendBot();
            AssertBot("最初の公開", Enumerable.Repeat((0, Bot.ModeNone), count).ToArray());
            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.EqualTo(new int[count]), "送った値");
            Assert.That(BotHold(count - 1), Is.EqualTo(Bot.HoldNone), "最後の行");
            Assert.That(BotHold(count), Is.EqualTo(Bot.HoldBadRow), "行の外");
            Assert.That(BotMode(count), Is.EqualTo(Bot.Unknown), "行の外");

            yield return WaitRealtime(1.5f);
            Assert.That(BotSends, Is.EqualTo(1), "操作がないのに送った");
            Assert.That(Read<int>(_bot, nameof(Bot.sentCount)), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator 同じ行の同時の要求は先に受理した1件だけが成立し別の行は送信前も送信中も両方残る()
        {
            yield return PlaceWithBot();
            int a = Session.SpawnRemotePlayer("A").playerId;
            int b = Session.SpawnRemotePlayer("B").playerId;

            // 送信前。
            Assert.That(RequestBot(a, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestUse));
            Assert.That(RequestBot(b, 0, 0, Bot.ModeAttack), Is.EqualTo(Bot.RequestOtherRevision), "同じ行の 2 件目");
            Assert.That(RequestBot(b, 1, 0, Bot.ModeAttack), Is.EqualTo(Bot.RequestUse), "別の行");
            AssertBot("公開するまで確定値は変えない", (0, 0), (0, 0));
            SendBot();
            AssertBot("送信前の別の行", (1, Bot.ModeMove), (1, Bot.ModeAttack));

            // 送信中。
            Assert.That(RequestBot(a, 0, 1, Bot.ModeAttack), Is.EqualTo(Bot.RequestUse));
            _bot.OnPreSerialization();
            int sends = BotSends;
            Assert.That(RequestBot(b, 1, 1, Bot.ModeNone), Is.EqualTo(Bot.RequestUse));
            Assert.That(RequestBot(b, 0, 1, Bot.ModeNone), Is.EqualTo(Bot.RequestOtherRevision), "送信中の同じ行の 2 件目");
            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.EqualTo(BotRows((2, Bot.ModeAttack), (1, Bot.ModeAttack))), "送信中の版が変わった");
            Assert.That(BotSends, Is.EqualTo(sends), "送信中に重ねて頼んだ");
            FinishBotSend(true);
            AssertBot("送った版だけを確定する", (2, Bot.ModeAttack), (1, Bot.ModeAttack));
            Assert.That(BotSends, Is.EqualTo(sends + 1), "送信中の変更を続けて送らない");
            SendBot();
            AssertBot("送信中の別の行", (2, Bot.ModeAttack), (2, Bot.ModeNone));
            Assert.That(BotSends, Is.EqualTo(sends + 1), "全部送ったのにまだ頼む");
            Assert.That(Read<int>(_bot, nameof(Bot.lastSentBytes)), Is.EqualTo(24), "送った大きさ");
        }

        [UnityTest]
        public IEnumerator 同値の要求と元のモードへ戻った後の古い要求と上限の改訂の変更は改訂も送信も増やさない()
        {
            yield return PlaceWithBot();
            int a = Session.SpawnRemotePlayer("A").playerId;
            int sends = BotSends;
            Assert.That(RequestBot(a, 0, 0, Bot.ModeNone), Is.EqualTo(Bot.RequestSame));
            Assert.That(PressBot(0, Bot.ModeNone), Is.False, "今と同じモードの押下");
            Assert.That(BotSends, Is.EqualTo(sends), "同値で送った");
            AssertBot("同値", (0, 0), (0, 0));

            Assert.That(RequestBot(a, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestUse));
            SendBot();
            Assert.That(RequestBot(a, 0, 1, Bot.ModeNone), Is.EqualTo(Bot.RequestUse));
            SendBot();
            sends = BotSends;
            Assert.That(RequestBot(a, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestOtherRevision), "最初の「なし」を見た要求");
            Assert.That(RequestBot(a, 0, 1, Bot.ModeAttack), Is.EqualTo(Bot.RequestOtherRevision), "「移動」を見た要求");
            Assert.That(BotSends, Is.EqualTo(sends), "古い要求で送った");
            AssertBot("なし→移動→なし", (2, 0), (0, 0));

            ReceiveBot(BotRows((Bot.MaxRevision, Bot.ModeMove), (0, 0)));
            AssertBot("上限の改訂を受けた（判定にならない）", (Bot.MaxRevision, Bot.ModeMove), (0, 0));
            Assert.That(RequestBot(a, 0, Bot.MaxRevision, Bot.ModeNone), Is.EqualTo(Bot.RequestLimit));
            Assert.That(BotHold(0), Is.EqualTo(Bot.HoldRevisionLimit));
            Assert.That(CanPressBot(0, Bot.ModeNone), Is.False);
            Assert.That(CanPressBot(1, Bot.ModeMove), Is.True, "ほかの行");
            Assert.That(BotSends, Is.EqualTo(sends), "上限の行で送った");
        }

        [UnityTest]
        public IEnumerator いない人と範囲の外の行やモードとオーナーでない端末と所有を失った直後の要求は受け付けない()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            Assert.That(RequestBot(Bot.NoPlayer, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestWrongSender));
            Assert.That(RequestBot(9999, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestWrongSender), "インスタンスにいない人");
            Assert.That(RequestBot(a.playerId, -1, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestBadRow));
            Assert.That(RequestBot(a.playerId, 2, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestBadRow));
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeReserved), Is.EqualTo(Bot.RequestBadMode));

            // 所有権は移ったが、所有の印はまだ下りていない瞬間。
            Session.SetOwner(a, _bot.gameObject);
            _bot.SetProgramVariable(nameof(Bot.isOwnerMode), true);
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestNotOwner), "所有を失った直後");
            _bot.SetProgramVariable(nameof(Bot.isOwnerMode), false);
            yield return null;
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestNotOwner), "オーナーでない端末");
            Assert.That(BotArray(nameof(Bot.workingEntries)), Is.EqualTo(new int[2]), "断った要求で値が変わった");
            Assert.That(Read<int>(_bot, nameof(Bot.acceptedRequests)), Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator 受けた配列は1行でも古いか食い違うか使えなければどの行も使わず食い違いは新しい設定を受けるまで保留する()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveBot(a);
            AssertBot("公開した後の受付の交代", (0, 0), (0, 0));
            ReceiveBot(BotRows((3, Bot.ModeMove), (5, Bot.ModeAttack)));
            AssertBot("新しい配列", (3, Bot.ModeMove), (5, Bot.ModeAttack));

            // 使えない配列と、遅れて届いた古い配列。確定はそのまま。
            ReceiveBot(BotRows((4, Bot.ModeMove), (6, Bot.ModeReserved)));
            ReceiveBot(BotRows((4, Bot.ModeMove)));
            ReceiveBot(Bot.Pack(4, Bot.ModeMove), Bot.Unpublished);
            ReceiveBot(BotRows((3, Bot.ModeMove), (4, Bot.ModeNone)));
            ReceiveBot(0, 0);
            Assert.That(Read<int>(_bot, nameof(Bot.rejectedCount)), Is.EqualTo(5));
            AssertBot("使えない配列と古い配列", (3, Bot.ModeMove), (5, Bot.ModeAttack));

            // 同じ改訂の違う値と、新旧の混在。確定値は表示に残し、使用と変更は止める。
            foreach (int[] conflict in new[] { BotRows((3, Bot.ModeAttack), (6, Bot.ModeNone)), BotRows((4, Bot.ModeAttack), (4, Bot.ModeNone)) })
            {
                ReceiveBot(conflict);
                AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "食い違い");
                Assert.That(BotMode(0), Is.EqualTo(Bot.ModeMove), "過去の確定値の表示");
                Assert.That(BotRevision(0), Is.EqualTo(3));
                Assert.That(BotEntry(1), Is.EqualTo(Bot.Pack(5, Bot.ModeAttack)), "食い違う配列の一部を使った");
                ReceiveBot(BotRows((3, Bot.ModeMove), (4, Bot.ModeNone)));
                Assert.That(BotState, Is.EqualTo(Bot.StateHandover), "古い配列で保留を解いた");
                ReceiveBot(BotRows((3, Bot.ModeMove), (5, Bot.ModeAttack)));
                AssertBot("確定値と同じ配列で確かめ直した", (3, Bot.ModeMove), (5, Bot.ModeAttack));
            }

            // 食い違ったまま所有権が来ても、既定値や手元の値で始めない。
            ReceiveBot(BotRows((3, Bot.ModeAttack), (5, Bot.ModeAttack)));
            int sends = BotSends;
            yield return GiveBot(Networking.LocalPlayer);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "食い違ったままの引継ぎ");
            _bot.OnPreSerialization();
            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.All.EqualTo(Bot.Unpublished), "保留中の値を、使える設定として送った");
            Assert.That(BotSends, Is.EqualTo(sends), "保留中に送信を頼んだ");
            ReceiveBot(BotRows((4, Bot.ModeAttack), (5, Bot.ModeAttack)));
            AssertBot("遅れて届いた前のオーナーの設定で確かめ直した", (4, Bot.ModeAttack), (5, Bot.ModeAttack));
            Assert.That(RequestBot(a.playerId, 0, 4, Bot.ModeNone), Is.EqualTo(Bot.RequestUse), "確かめ直した後の受付");
        }

        [UnityTest]
        public IEnumerator オーナーが受理した変更と食い違う前のオーナーの設定が遅れて届くと未公開の変更を捨てて保留し所有が戻っても解かない()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            RequestBot(a.playerId, 0, 0, Bot.ModeAttack);
            int sends = BotSends;
            ReceiveBot(BotRows((1, Bot.ModeMove), (0, 0)));
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "オーナーが食い違いを受けた");
            Assert.That(BotArray(nameof(Bot.workingEntries)), Is.EqualTo(new int[2]), "未公開の変更が残っている");
            SendBot();
            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.All.EqualTo(Bot.Unpublished), "保留中に公開した");
            yield return GiveBot(a);
            yield return GiveBot(Networking.LocalPlayer);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "食い違いのまま所有が戻った");
            Assert.That(BotSends, Is.EqualTo(sends));

            ReceiveBot(BotRows((1, Bot.ModeMove), (0, 0)));
            AssertBot("前のオーナーの公開済みの設定で確かめ直した", (1, Bot.ModeMove), (0, 0));

            // 受信の処理を通らずに同期変数だけが新しい。疑いは、根拠の配列が消えた後の所有の移動でも残す。
            yield return GiveBot(a);
            _bot.SetProgramVariable(nameof(Bot.syncEntries), BotRows((2, Bot.ModeAttack), (0, 0)));
            yield return GiveBot(Networking.LocalPlayer);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "確定値より新しい現在値での引継ぎ");
            _bot.OnPreSerialization();
            yield return GiveBot(a);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "根拠の配列が消えた後");
        }

        [UnityTest]
        public IEnumerator オーナーでない端末の押下は行と見ていた改訂とRと希望をこの順でオーナー宛てに送る()
        {
            yield return PlaceWithBot();
            yield return GiveBot(Session.SpawnRemotePlayer("A"));
            ReceiveBot(BotRows((0, 0), (3, Bot.ModeMove)));
            Assert.That(PressBot(1, Bot.ModeAttack), Is.True);
            yield return null;
            yield return null;

            // ClientSim はオーナー宛てのイベントを自分で実行するので、送った引数がそのまま残る。
            string[] names = { nameof(Bot.incomingIndex), nameof(Bot.incomingRevision), nameof(Bot.incomingRequest), nameof(Bot.incomingMode), nameof(Bot.incomingPlayer) };
            Assert.That(names.Select(name => Read<int>(_bot, name)), Is.EqualTo(new[] { 1, 3, 0, Bot.ModeAttack, Networking.LocalPlayer.playerId }), string.Join("・", names));
            Assert.That(BotResult, Is.EqualTo(Bot.RequestNotOwner), "オーナーでない端末が受理した");
        }

        [UnityTest]
        public IEnumerator 途中参加はStartの前に受けた設定を使い受けるまでは未知のままで所有権だけが来ても初期化しない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");

            yield return StartBotAfter(a, () => ReceiveBot(BotRows((2, Bot.ModeAttack), (0, 0))));
            AssertBot("Start の前に受けた", (2, Bot.ModeAttack), (0, 0));
            Assert.That(BotPending(0), Is.EqualTo(Bot.PendingNone), "過去の押下を再生した");

            yield return StartBotAfter(a, () => { });
            AssertBotHeld(Bot.StateWaitingSync, Bot.HoldWaitingSync, "まだ受けていない");
            Assert.That(BotMode(0), Is.EqualTo(Bot.Unknown), "受ける前に「なし」を確定にした");
            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.EqualTo(new[] { Bot.Unpublished, Bot.Unpublished }), "同期変数の行の数");
            ReceiveBot(BotRows((1, Bot.ModeMove), (0, 0)));
            AssertBot("現値の遅着", (1, Bot.ModeMove), (0, 0));

            // 最初の公開の前に、前のオーナーが退出した。
            yield return StartBotAfter(a, () => { });
            yield return GiveBot(Networking.LocalPlayer);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "受けずに所有権が来た");
            Assert.That(BotMode(0), Is.EqualTo(Bot.Unknown));
            Assert.That(BotSends, Is.EqualTo(0), "引継ぎが不明なまま既定値を公開した");
            ReceiveBot(BotRows((1, Bot.ModeMove), (0, 0)));
            AssertBot("遅れて届いた現値", (1, Bot.ModeMove), (0, 0));

            yield return StartBotAfter(a, () =>
            {
                Session.SetOwner(Networking.LocalPlayer, _bot.gameObject);
                NotifyOwnerBeforeStart(_bot, Networking.LocalPlayer);
            });
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "Start の前に所有権だけが来た");
            Assert.That(BotSends, Is.EqualTo(0));

            yield return StartBotAfter(a, () =>
            {
                ReceiveBot(BotRows((2, Bot.ModeAttack), (0, 0)));
                Session.SetOwner(Networking.LocalPlayer, _bot.gameObject);
                NotifyOwnerBeforeStart(_bot, Networking.LocalPlayer);
            });
            AssertBot("Start の前に設定と所有権が来た", (2, Bot.ModeAttack), (0, 0));
            Assert.That(Flag(_bot, nameof(Bot.isOwnerMode)), Is.True);
            Assert.That(BotSends, Is.EqualTo(0), "引き継いだだけで送った");
            Assert.That(RequestBot(a.playerId, 1, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestUse), "引き継いだ後の受付");
        }

        [UnityTest]
        public IEnumerator 送信に失敗しても確定値を保ち間に受理した別の行と一緒に送り直し前のオーナーになった後は送り直さない()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            RequestBot(a.playerId, 0, 0, Bot.ModeMove);
            int sends = BotSends;
            SendBot(false);
            AssertBot("失敗しても直前の確定値", (0, 0), (0, 0));
            Assert.That(RequestBot(a.playerId, 1, 0, Bot.ModeAttack), Is.EqualTo(Bot.RequestUse));
            SendBot(false);
            Assert.That(BotSends, Is.EqualTo(sends), "間を置かずに送り直した");
            yield return WaitRealtime(Bot.RetryDelay + 0.3f);
            Assert.That(BotSends, Is.EqualTo(sends + 1), "送り直しの予約が 1 回でない");
            SendBot();
            AssertBot("再送の成功", (1, Bot.ModeMove), (1, Bot.ModeAttack));
            Assert.That(Read<int>(_bot, nameof(Bot.failedCount)), Is.EqualTo(2));

            // 予約の後に受付が代わった。公開していない変更は残らない。
            RequestBot(a.playerId, 0, 1, Bot.ModeNone);
            SendBot(false);
            sends = BotSends;
            yield return GiveBot(a);
            yield return WaitRealtime(Bot.RetryDelay + 0.3f);
            Assert.That(BotSends, Is.EqualTo(sends), "前のオーナーが送り直した");
            AssertBot("公開済みの設定に戻る", (1, Bot.ModeMove), (1, Bot.ModeAttack));
            yield return GiveBot(Networking.LocalPlayer);
            AssertBot("公開済みの設定を引き継ぐ", (1, Bot.ModeMove), (1, Bot.ModeAttack));
            Assert.That(BotSends, Is.EqualTo(sends), "引き継いだだけで送った");

            // 送信の結果を知る前に受付が代わった。届いたかどうかが分からないので保留し、遅れて届いた結果は使わない。
            RequestBot(a.playerId, 0, 1, Bot.ModeAttack);
            _bot.OnPreSerialization();
            yield return GiveBot(a);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "送信中の交代");
            FinishBotSend(true);
            yield return GiveBot(Networking.LocalPlayer);
            FinishBotSend(true);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "前の所有の間の送信の結果");
            Assert.That(BotRevision(0), Is.EqualTo(1), "前の所有の間の送信の結果で確定した");
        }

        [UnityTest]
        public IEnumerator 最初の公開に失敗したら送り直し公開の前に受付が代わったら戻ってきても初期化し直さない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return SpawnBot();
            SendBot(false);
            Assert.That(BotState, Is.EqualTo(Bot.StateWaitingPublish), "失敗した公開を確定にした");
            Assert.That(BotArray(nameof(Bot.syncEntries)), Is.All.EqualTo(Bot.Unpublished), "届かなかった既定値が残っている");
            yield return WaitRealtime(Bot.RetryDelay + 0.3f);
            Assert.That(BotSends, Is.EqualTo(2), "最初の公開を送り直さない");

            yield return GiveBot(a);
            AssertBotHeld(Bot.StateWaitingSync, Bot.HoldWaitingSync, "公開の前の交代");
            yield return GiveBot(Networking.LocalPlayer);
            AssertBotHeld(Bot.StateHandover, Bot.HoldHandover, "公開の前に渡して戻ってきた");
            Assert.That(BotSends, Is.EqualTo(2), "既定値を公開し直した");
        }

        [UnityTest]
        public IEnumerator 押した要求は確定値で結果が決まり3秒で未確認になって押し直せ受付の交代や連打では送り直さない()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveBot(a);

            Assert.That(PressBot(0, Bot.ModeMove), Is.True);
            Assert.That(PressBot(1, Bot.ModeMove), Is.True, "別の行");
            Assert.That(BotPending(0), Is.EqualTo(Bot.PendingRequested));
            Assert.That(BotHold(0), Is.EqualTo(Bot.HoldPending));
            for (int count = 0; count < 5; count++)
            {
                Assert.That(PressBot(0, Bot.ModeAttack), Is.False, "結果が決まる前の同じ行の連打");
            }

            Assert.That(Networking.GetOwner(_bot.gameObject).playerId, Is.EqualTo(a.playerId), "押して所有権を取った");
            Assert.That(BotMode(0), Is.EqualTo(Bot.ModeNone), "要求だけで確定値が変わった");
            yield return GiveBot(b);
            yield return WaitRealtime(Bot.PendingTimeout + 0.2f);
            Assert.That(Read<int>(_bot, nameof(Bot.sentRequests)), Is.EqualTo(2), "自動で送り直した");
            Assert.That(BotPending(0), Is.EqualTo(Bot.PendingUnconfirmed));
            Assert.That(CanPressBot(0, Bot.ModeAttack), Is.True, "未確認の後に押し直せない");

            // 未確認の後に届いた確定値。希望と同じ行と、ほかの人の別の希望が通った行。
            ReceiveBot(BotRows((1, Bot.ModeMove), (1, Bot.ModeAttack)));
            AssertBot("未確認の後の確定値", (1, Bot.ModeMove), (1, Bot.ModeAttack));
            Assert.That(BotPending(0), Is.EqualTo(Bot.PendingApplied));
            Assert.That(BotPending(1), Is.EqualTo(Bot.PendingOther));
            Assert.That(PressBot(0, Bot.ModeAttack), Is.True, "結果が決まった後の別の押下");
            Assert.That(Read<int>(_bot, nameof(Bot.sentRequests)), Is.EqualTo(3));

            // オーナー自身の押下も、公開が済むまで要求中にする。
            ReceiveBot(BotRows((2, Bot.ModeAttack), (1, Bot.ModeAttack)));
            yield return GiveBot(Networking.LocalPlayer);
            Assert.That(PressBot(1, Bot.ModeNone), Is.True);
            Assert.That(BotResult, Is.EqualTo(Bot.RequestUse), "オーナー自身の押下");
            Assert.That(BotPending(1), Is.EqualTo(Bot.PendingRequested), "公開の前に反映済みにした");
            SendBot();
            Assert.That(BotPending(1), Is.EqualTo(Bot.PendingApplied));
            AssertBot("オーナー自身の押下", (2, Bot.ModeAttack), (2, Bot.ModeNone));
        }

        [UnityTest]
        public IEnumerator 前のRの要求とリセットの途中と次のRが先に届いた間は変更を断り全車が完了すると受け付ける()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            yield return WaitSettle();
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove, 0), Is.EqualTo(Bot.RequestOtherReset), "前の R の要求");
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestResetInProgress), "全車が未完");
            Assert.That(BotHold(0), Is.EqualTo(Bot.HoldReset));
            Assert.That(PressBot(0, Bot.ModeMove), Is.False, "リセット中の押下");

            InjectApplied(_other, a.playerId, Time.realtimeSinceStartup, 1);
            yield return WaitSettle();
            AssertSettled(2, "R=1（判定にならない）");
            InjectRegion(_other, 0, a.playerId, 2);
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestResetInProgress), "次の R が領域に先に届いた");
            AssertBot("断った要求", (0, 0), (0, 0));

            InjectRequest(a.playerId, 0);
            InjectApplied(_other, a.playerId, Time.realtimeSinceStartup, 2);
            yield return WaitSettle();
            AssertSettled(2, "R=2（判定にならない）");
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestUse), "全車が完了した後");
        }

        [UnityTest]
        public IEnumerator 有人中と破壊中にも変更でき通常の復活と全車リセットの後も設定を保ち操作の入力と発射番号と所有者は変わらない()
        {
            yield return PlaceWithBot();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 1f));
            yield return PhysicsSeconds(0.2f);
            yield return Board();
            StopAdapters();
            yield return null;

            string before = VehicleControls();
            Assert.That(RequestBot(a.playerId, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestUse), "有人中の変更");
            SendBot();
            yield return PhysicsSeconds(0.2f);
            Assert.That(VehicleControls(), Is.EqualTo(before), "設定の変更で車両の操作や所有が変わった");

            DestroyByHits(1);
            Assert.That(RequestBot(a.playerId, 0, 1, Bot.ModeAttack), Is.EqualTo(Bot.RequestUse), "HP 0 の変更");
            SendBot();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Read<int>(LifeUdon, nameof(Life.health)) == 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(Read<int>(LifeUdon, nameof(Life.health)), Is.EqualTo(100), "復活しない（判定にならない）");
            AssertBot("通常の復活の後", (2, Bot.ModeAttack), (0, 0));

            InjectRequest(a.playerId, 0);
            yield return WaitSettle();
            AssertSettled(2, "全車リセット（判定にならない）");
            AssertBot("全車リセットの後", (2, Bot.ModeAttack), (0, 0));
        }

        /// <summary>車両ごとの、採用した入力・発射番号・車体と武器のオーナー。</summary>
        private string VehicleControls()
        {
            return string.Join(" ", new[] { _vehicleRoot, _other }.Select(root =>
            {
                UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(root);
                UdonBehaviour weapon = Regions(root)[2];
                return string.Join("/", vehicle.GetProgramVariable(nameof(YakimaTankVehicle.throttleInput)), vehicle.GetProgramVariable(nameof(YakimaTankVehicle.steerInput)),
                    vehicle.GetProgramVariable(nameof(YakimaTankVehicle.brakeInput)), weapon.GetProgramVariable(nameof(Weapon.fireNumber)), OwnerId(root),
                    OwnerId(weapon.gameObject), Regions(root)[0].GetProgramVariable(nameof(Sync.epoch)));
            }));
        }

        [UnityTest]
        public IEnumerator 受付の参照がないか車両が欠けた設定は設定不備として変更を断る()
        {
            yield return PlaceWithBot();
            int a = Session.SpawnRemotePlayer("A").playerId;
            object registry = _reset.GetProgramVariable(nameof(Reset.registry));
            _reset.SetProgramVariable(nameof(Reset.registry), SpawnRegistryWithoutVehicles(2));
            AssertBotHeld(Bot.StateMisconfigured, Bot.HoldMisconfigured, "欠けた車両");
            Assert.That(RequestBot(a, 0, 0, Bot.ModeMove), Is.EqualTo(Bot.RequestBadRow));
            _reset.SetProgramVariable(nameof(Reset.registry), SpawnRegistryWithoutVehicles(3));
            AssertBotHeld(Bot.StateMisconfigured, Bot.HoldMisconfigured, "行の数と違う台数");
            _reset.SetProgramVariable(nameof(Reset.registry), registry);
            AssertBot("参照が戻った", (0, 0), (0, 0));

            _bot.SetProgramVariable(nameof(Bot.resetController), null);
            AssertBotHeld(Bot.StateMisconfigured, Bot.HoldMisconfigured, "受付がない");
            Assert.That(BotMode(0), Is.EqualTo(Bot.ModeNone), "過去の確定値の表示");
        }
    }
}
