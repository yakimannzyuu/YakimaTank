using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using BotButton = Yakimannzyuu.YakimaTank.YakimaTankBotModeButton;
using BotRow = Yakimannzyuu.YakimaTank.YakimaTankBotPanelRow;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 管理パネルの Bot の行とボタン（#6 P1-3）。2 行のパネルを、2 台の一覧・全車両リセットの受付とつないで動かす。
    /// ほかの端末の要求と受信の入れ方は、設定のテストと同じ。0 番が自分の車両、1 番が相手。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private const string FreeToChange = "変更できます";

        /// <summary>試験のパネルには経路を入れないので、資格が成り立っても走らない。走る試験は BotPatrol のファイルにある。</summary>
        private const string NoRoute = "保留・経路なし";

        private GameObject _botPanel;

        private UdonBehaviour PanelRow(int index)
        {
            return _botPanel.transform.Find(YakimaTankBotPanelPlacement.RowName(index)).GetComponent<UdonBehaviour>();
        }

        private UdonBehaviour PanelButton(int index, int mode)
        {
            return PanelRow(index).transform.Find(YakimaTankBotPanelPlacement.ButtonPrefix + mode).GetComponent<UdonBehaviour>();
        }

        /// <summary>
        /// 2 行のパネルを置く。owner を渡せば、その人の設定として Start の前から始める（途中参加）。
        /// teams は車両ごとの陣営（既定は A と B）。3 台目からは行がないが、設定と陣営は持つ。
        /// </summary>
        private IEnumerator SpawnPanel(VRCPlayerApi owner = null, int[] teams = null)
        {
            teams = teams ?? new[] { Bot.TeamA, Bot.TeamB };
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(BotPanelPrefabPath);
            Assert.That(prefab, Is.Not.Null, "パネルの Prefab がない");
            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            _botPanel = Object.Instantiate(prefab, holder.transform);
            foreach (UdonBehaviour behaviour in _botPanel.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }

            _bot = _botPanel.transform.Find(YakimaTankBotPanelPlacement.SettingsName).GetComponent<UdonBehaviour>();
            _bot.SetProgramVariable(nameof(Bot.resetController), _reset);
            _bot.SetProgramVariable(nameof(Bot.registry), Read<UdonBehaviour>(_reset, nameof(Reset.registry)));
            _bot.SetProgramVariable(nameof(Bot.slotNames), new[] { "A1", "B1", "C1", "D1" }.Take(teams.Length).ToArray());
            _bot.SetProgramVariable(nameof(Bot.teamIds), teams);
            _bot.SetProgramVariable(nameof(Bot.displayNames), new[] { "Own", "Other", "Third", "Fourth" }.Take(teams.Length).ToArray());
            if (owner != null)
            {
                Session.SetOwner(owner, _bot.gameObject);
            }

            _botPanel.transform.SetParent(null, true);
            Object.Destroy(holder);
            yield return WaitPanel();
        }

        /// <summary>車両 2 台・リセットの受付・2 行のパネルを置き、最初の公開まで済ませる。</summary>
        private IEnumerator PlaceWithPanel()
        {
            yield return PlaceWithReset();
            yield return SpawnPanel();
            SendBot();
            AssertBot("最初の公開（判定にならない）", (0, 0), (0, 0));
            yield return WaitPanel();
        }

        /// <summary>パネルが自分で更新するのを待つ（テストから更新を呼ばない）。</summary>
        private static IEnumerator WaitPanel()
        {
            yield return WaitRealtime(Bot.DisplayInterval + 0.1f);
            yield return null;
        }

        private static void PressPanel(UdonBehaviour button)
        {
            button.SendCustomEvent(InteractEvent);
        }

        /// <summary>行の 3 つの欄と、3 つのボタンの面。selected は選択の枠、pending は要求中の面のモード（なければ Unknown）。</summary>
        private void AssertRow(int index, string health, string control, string request, int selected, string message, int pending = Bot.Unknown)
        {
            UdonBehaviour row = PanelRow(index);
            string[] shown = { nameof(BotRow.shownHealth), nameof(BotRow.shownControl), nameof(BotRow.shownRequest) };
            Assert.That(shown.Select(name => Read<string>(row, name)), Is.EqualTo(new[] { health, control, request }), $"{message}（{index + 1} 行目の HP・操縦・変更）");
            for (int mode = 0; mode < YakimaTankBotPanelPlacement.ButtonsPerRow; mode++)
            {
                int face = mode == selected ? BotButton.FaceSelected : mode == pending ? BotButton.FacePending : BotButton.FaceNormal;
                UdonBehaviour button = PanelButton(index, mode);
                Assert.That(Read<int>(button, nameof(BotButton.displayFace)), Is.EqualTo(face), $"{message}（{index + 1} 行目のモード {mode} の面）");
                bool[] active = new[] { nameof(BotButton.normalFace), nameof(BotButton.selectedFace), nameof(BotButton.pendingFace) }
                    .Select(name => Read<GameObject>(button, name).activeSelf).ToArray();
                Assert.That(active, Is.EqualTo(new[] { face == BotButton.FaceNormal, face == BotButton.FaceSelected, face == BotButton.FacePending }), message + "（出ている面）");
            }
        }

        /// <summary>行とそのボタンが、文字か面を書き換えた数。</summary>
        private int PanelWrites(int index)
        {
            return Read<int>(PanelRow(index), nameof(BotRow.displayWrites)) +
                   Enumerable.Range(0, YakimaTankBotPanelPlacement.ButtonsPerRow).Sum(mode => Read<int>(PanelButton(index, mode), nameof(BotButton.displayWrites)));
        }

        [UnityTest]
        public IEnumerator パネルは設定と車両の状態を受けるまで仮のHPも選択も出さず届いた物から出す()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            GameObject clone = CloneBeforeStart(a);
            yield return StartClone();
            SpawnReset(SpawnRegistry(_vehicleRoot, clone));
            yield return PhysicsSeconds(0.5f);
            yield return SpawnPanel(a);

            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownIdentity)), Is.EqualTo("A軍 A1｜01・Own"));
            Assert.That(Read<string>(PanelRow(1), nameof(BotRow.shownIdentity)), Is.EqualTo("B軍 B1｜02・Other"));
            AssertRow(0, "HP 100/100・稼働", "空席", "同期待ち・変更不可", Bot.Unknown, "設定を受ける前");
            AssertRow(1, "HP —・同期待ち", "同期待ち", "同期待ち・変更不可", Bot.Unknown, "車両の状態も設定も受ける前");
            PressPanel(PanelButton(0, Bot.ModeMove));
            Assert.That(Read<int>(_bot, nameof(Bot.sentRequests)), Is.EqualTo(0), "受ける前の押下を送った");

            ReceiveBot(BotRows((0, 0), (2, Bot.ModeAttack)));
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", "停止", "同期待ち・変更不可", Bot.ModeNone, "設定だけを受けた");
            AssertRow(1, "HP —・同期待ち", "同期待ち", "同期待ち・変更不可", Bot.ModeAttack, "設定だけを受けた");

            InjectApplied(clone, a.playerId, Time.realtimeSinceStartup, 0, health: 60);
            yield return WaitPanel();
            AssertRow(1, "HP 60/100・稼働", NoRoute, FreeToChange, Bot.ModeAttack, "車両の状態も受けた");
        }

        [UnityTest]
        public IEnumerator ボタンを押すと公開まで元の選択のまま要求中を出し公開すると押した行だけが変わる()
        {
            yield return PlaceWithPanel();
            AssertRow(0, "HP 100/100・稼働", "停止", FreeToChange, Bot.ModeNone, "最初");
            AssertRow(1, "HP 100/100・稼働", "停止", FreeToChange, Bot.ModeNone, "最初");
            int otherWrites = PanelWrites(1);

            PressPanel(PanelButton(0, Bot.ModeMove));
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", "停止", "要求中", Bot.ModeNone, "押した直後", Bot.ModeMove);

            SendBot();
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", NoRoute, "反映済み", Bot.ModeMove, "公開した後");
            yield return WaitPanel();
            AssertRow(1, "HP 100/100・稼働", "停止", FreeToChange, Bot.ModeNone, "押していない行");
            Assert.That(PanelWrites(1), Is.EqualTo(otherWrites), "押していない行を書き換えた");
        }

        [UnityTest]
        public IEnumerator 結果が届かない押下は3秒で未確認になって送り直さず後から届いた設定と同じ行の競合では確定した選択を出す()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveBot(a);
            PressPanel(PanelButton(0, Bot.ModeMove));
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", "停止", "要求中", Bot.ModeNone, "送った直後", Bot.ModeMove);

            yield return WaitRealtime(Bot.PendingTimeout);
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", "停止", "未確認・押し直せます", Bot.ModeNone, "3 秒の後");
            Assert.That(Read<int>(_bot, nameof(Bot.sentRequests)), Is.EqualTo(1), "自動で送り直した");

            ReceiveBot(BotRows((1, Bot.ModeMove), (0, 0)));
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", NoRoute, "反映済み", Bot.ModeMove, "未確認の後に届いた");
            ReceiveBot(BotRows((2, Bot.ModeNone), (0, 0)));
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", "停止", "別の変更を反映", Bot.ModeNone, "反映された後にほかの人が変えた");

            // 同じ行で、ほかの人の希望が先に通った。
            PressPanel(PanelButton(0, Bot.ModeMove));
            ReceiveBot(BotRows((3, Bot.ModeAttack), (0, 0)));
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", NoRoute, "別の変更を反映", Bot.ModeAttack, "競合");
        }

        [UnityTest]
        public IEnumerator 乗車中と破壊中にも変えられ操縦とHPと設定の表示は混ざらず復活の後も設定とRを保つ()
        {
            yield return PlaceWithPanel();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 2f));
            yield return PhysicsSeconds(0.2f);
            yield return Board();
            StopAdapters();
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", "手動", FreeToChange, Bot.ModeNone, "乗車中");
            PressPanel(PanelButton(0, Bot.ModeMove));
            SendBot();
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", "手動", "反映済み", Bot.ModeMove, "乗車中の変更");

            DestroyByHits(1);
            PressPanel(PanelButton(0, Bot.ModeAttack));
            SendBot();
            yield return WaitPanel();
            Assert.That(Health, Is.EqualTo(0), "破壊中の変更で HP が変わった");
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownHealth)), Is.EqualTo("HP 0/100・破壊・復活待ち"));
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownRequest)), Is.EqualTo("反映済み"), "破壊中の変更");

            float deadline = Time.realtimeSinceStartup + 6f;
            while (Health == 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", NoRoute, "反映済み", Bot.ModeAttack, "通常の復活の後");
            Assert.That(RequestNumber, Is.EqualTo(0), "通常の復活で R が進んだ");
        }

        [UnityTest]
        public IEnumerator 座席の通知と運転手の片方だけが届いた間は順番によらず乗車待ちで両方そろうと手動になる()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            InjectApplied(_other, a.playerId, Time.realtimeSinceStartup, 0);
            Assert.That(RequestBot(a.playerId, 1, 0, Bot.ModeAttack), Is.EqualTo(Bot.RequestUse));
            SendBot();
            yield return WaitPanel();
            AssertRow(1, "HP 100/100・稼働", NoRoute, FreeToChange, Bot.ModeAttack, "空席（判定にならない）");

            UdonBehaviour seat = YakimaTankRuntimeValues.FindBehaviour(_other, typeof(YakimaTankSeat));
            void Refresh(int occupant, int driver)
            {
                InjectInto(Regions(_other)[0], a.playerId, Read<int>(Regions(_other)[0], nameof(Sync.epoch)), Time.realtimeSinceStartup, _other.transform.position,
                    _other.transform.rotation, Vector3.zero, true, driver: driver);
                seat.SetProgramVariable(nameof(YakimaTankSeat.occupantId), occupant);
                _bot.SendCustomEvent(nameof(Bot._RefreshPanel));
            }

            Refresh(YakimaTankSeat.NoPlayer, a.playerId);
            AssertRow(1, "HP 100/100・稼働", "乗車待ち", FreeToChange, Bot.ModeAttack, "運転手が先");
            yield return null;
            Refresh(YakimaTankSeat.NoPlayer, Sync.NoPlayer);
            yield return null;
            Refresh(a.playerId, Sync.NoPlayer);
            AssertRow(1, "HP 100/100・稼働", "乗車待ち", FreeToChange, Bot.ModeAttack, "座席が先");
            yield return null;
            Refresh(a.playerId, a.playerId);
            AssertRow(1, "HP 100/100・稼働", "手動", FreeToChange, Bot.ModeAttack, "両方");
        }

        [UnityTest]
        public IEnumerator 実行中もパネルの構成の確かめは生成したままの行を問題にしない()
        {
            yield return PlaceWithPanel();
            var managed = new GameObject(YakimaTankScenePlacement.RootName);
            Transform panel = new GameObject(YakimaTankResetPanelPlacement.PanelName).transform;
            panel.SetParent(managed.transform, false);
            _botPanel.name = YakimaTankResetPanelPlacement.VehicleRowsName;
            _botPanel.transform.SetParent(panel, false);
            _botPanel.transform.localPosition = YakimaTankResetPanelPlacement.VehicleRowsPosition;
            Assert.That(_bot.GetComponents<Component>().Any(c => c.GetType().Name == "ClientSimUdonHelper"), Is.True, "ClientSim が部品を足していない（判定にならない）");
            Assert.That(YakimaTankBotPanelPlacement.StructureProblems(managed.scene), Is.Empty);
        }

        [UnityTest]
        public IEnumerator 受付の引継ぎを確かめられない間は確定した選択を残して引継ぎ確認中を出し押しても送らない()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveBot(a);
            ReceiveBot(BotRows((1, Bot.ModeMove), (0, 0)));

            // 受信の処理を通らずに、同期変数だけが確定値より新しい。
            _bot.SetProgramVariable(nameof(Bot.syncEntries), BotRows((2, Bot.ModeAttack), (0, 0)));
            yield return GiveBot(Networking.LocalPlayer);
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", "保留・設定待ち", "引継ぎ確認中・変更不可", Bot.ModeMove, "引継ぎの確認中");
            PressPanel(PanelButton(0, Bot.ModeNone));
            Assert.That(Read<int>(_bot, nameof(Bot.sentRequests)), Is.EqualTo(0), "引継ぎの確認中の押下を送った");

            ReceiveBot(BotRows((2, Bot.ModeAttack), (0, 0)));
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", NoRoute, FreeToChange, Bot.ModeAttack, "確かめ直した後");
        }

        [UnityTest]
        public IEnumerator 車両を出し直すと同じ行が新しい車両を引き前の車両のHPと運転手を出さず別の一覧の車両は設定不備にする()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            DestroyByHits(1);
            Part(typeof(YakimaTankSeat)).SetProgramVariable(nameof(YakimaTankSeat.occupantId), a.playerId);
            _bot.SendCustomEvent(nameof(Bot._RefreshPanel));
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownHealth)), Does.StartWith("HP 0/100"), "前の車両（判定にならない）");
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownControl)), Is.EqualTo("乗車待ち"), "前の車両（判定にならない）");
            Part(typeof(YakimaTankSeat)).SetProgramVariable(nameof(YakimaTankSeat.occupantId), YakimaTankSeat.NoPlayer);
            yield return HandOverBeforeDestroy(a);

            GameObject old = _vehicleRoot;
            _vehicleRoot = YakimaTankPlayTuning.Respawn(_vehicleRoot, _prefab, Working(_ => { }));
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return PhysicsSeconds(0.5f);
            yield return WaitPanel();
            Assert.That(old == null, Is.True, "前の車両が残っている（判定にならない）");
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.botDriver)), Is.SameAs(BotDriver(0)), "同じ番号の Bot の部品が新しい車両に付かない");
            string health = $"HP {Health}/100";
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownHealth)), Does.StartWith(health), "新しい車両の HP");
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownControl)), Is.EqualTo("停止"), "前の車両の運転手");

            // 新しい車両の変化に追随する。
            LifeUdon.SetProgramVariable(nameof(Life.health), 40);
            yield return WaitPanel();
            Assert.That(Read<string>(PanelRow(0), nameof(BotRow.shownHealth)), Is.EqualTo("HP 40/100・稼働"), "新しい車両の HP に追随しない");

            _bot.SetProgramVariable(nameof(Bot.registry), SpawnRegistryWithoutVehicles(2));
            yield return WaitPanel();
            AssertRow(0, "HP —・設定不備", "設定不備", "設定不備・変更不可", Bot.ModeNone, "受付と違う一覧");
            PressPanel(PanelButton(0, Bot.ModeMove));
            Assert.That(Read<int>(_bot, nameof(Bot.sentRequests)), Is.EqualTo(0), "受付と違う一覧の行の押下を送った");
        }

        [UnityTest]
        public IEnumerator モードを変えても車両の入力と照準と発射は0のままで触らない間は送信も書き換えもせず更新の起点は1つ()
        {
            yield return PlaceWithPanel();
            string controls = VehicleControls();
            string aims = Aims();
            Vector3[] positions = { _vehicleRoot.transform.position, _other.transform.position };
            PressPanel(PanelButton(0, Bot.ModeMove));
            PressPanel(PanelButton(1, Bot.ModeAttack));
            SendBot();
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", NoRoute, "反映済み", Bot.ModeMove, "移動だけ");
            AssertRow(1, "HP 100/100・稼働", NoRoute, "反映済み", Bot.ModeAttack, "攻撃もする");

            int sends = BotSends;
            int writes = PanelWrites(0) + PanelWrites(1);
            int refreshes = Read<int>(_bot, nameof(Bot.displayRefreshes));
            float start = Time.time;
            yield return WaitRealtime(2f);
            float elapsed = Time.time - start;

            Assert.That(VehicleControls(), Is.EqualTo(controls), "設定だけで車両の入力・発射番号・所有が変わった");
            Assert.That(controls, Does.StartWith("0/0/0/0/"), "入力か発射番号が 0 でない");
            Assert.That(Aims(), Is.EqualTo(aims), "設定だけで照準が変わった");
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, positions[0]), Is.LessThan(0.02f), "動いた");
            Assert.That(Vector3.Distance(_other.transform.position, positions[1]), Is.LessThan(0.02f), "動いた");
            Assert.That(BotSends, Is.EqualTo(sends), "操作がないのに送った");
            Assert.That(PanelWrites(0) + PanelWrites(1), Is.EqualTo(writes), "変わらないのに書き換えた");
            int refreshed = Read<int>(_bot, nameof(Bot.displayRefreshes)) - refreshes;
            Assert.That(refreshed, Is.InRange(1, Mathf.CeilToInt(elapsed / Bot.DisplayInterval) + 1), "間隔より多く更新した");
        }

        /// <summary>2 台の武器の、砲塔と砲身の角度と装填。</summary>
        private string Aims()
        {
            return string.Join(" ", new[] { _vehicleRoot, _other }.Select(root =>
            {
                UdonBehaviour weapon = Regions(root)[2];
                weapon.OnPreSerialization();
                return $"{Read<float>(weapon, nameof(Weapon.syncYaw)):F2}/{Read<float>(weapon, nameof(Weapon.syncPitch)):F2}/{Read<bool>(weapon, nameof(Weapon.syncLoaded))}/{Read<int>(weapon, nameof(Weapon.syncFireNumber))}";
            }));
        }
    }
}
