using NUnit.Framework;
using UnityEngine;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>車体の同期の計算（仕様書 0.3.0 の 1.4・1.5）。</summary>
    public class YakimaTankSyncMathTests
    {
        private const int Owner = 1;
        private const int Other = 2;
        private const float Interval = 0.1f;

        private static int Classify(float sendTime = 10f, float lastUsed = 9f, int sender = Owner, byte format = Sync.SyncFormat,
            Vector3? position = null, Quaternion? rotation = null, Vector3? velocity = null, Vector3? angular = null, int applied = 0, int accepted = 0,
            int epoch = 0, int acceptedSender = Sync.NoPlayer, int acceptedEpoch = 0)
        {
            return Sync.ClassifyState(format, position ?? new Vector3(1f, 2f, 3f), rotation ?? Quaternion.Euler(0f, 30f, 0f),
                velocity ?? new Vector3(0f, 0f, 2f), angular ?? new Vector3(0f, 0.5f, 0f), sendTime, lastUsed, sender, Owner, applied, accepted,
                epoch, acceptedSender, acceptedEpoch);
        }

        [Test]
        public void 今のオーナーが送った正しい状態は使う()
        {
            Assert.That(Classify(), Is.EqualTo(Sync.StateUse));
        }

        [Test]
        public void ほかが正しく送った人だけが今のオーナーと違う状態は保留にする()
        {
            Assert.That(Classify(sender: Other), Is.EqualTo(Sync.StateHold));
        }

        [Test]
        public void 送った人がいない状態はオーナーが分からなくても使わない()
        {
            int kind = Sync.ClassifyState(Sync.SyncFormat, new Vector3(1f, 2f, 3f), Quaternion.identity, Vector3.zero, Vector3.zero,
                10f, 9f, Sync.NoPlayer, Sync.NoPlayer, 0, 0, 0, Sync.NoPlayer, 0);
            Assert.That(kind, Is.EqualTo(Sync.StateReject));
        }

        [Test]
        public void 形式が違う状態は使わない()
        {
            Assert.That(Classify(format: 2), Is.EqualTo(Sync.StateReject), "前の形式2は混ぜて使わない");
            Assert.That(Classify(format: 4), Is.EqualTo(Sync.StateReject), "知らない形式");
            Assert.That(Classify(format: 3), Is.EqualTo(Sync.StateUse), "今の形式3");
        }

        [Test]
        public void 形式3の拡張値は有人と無人と停止で決まった形だけが有効()
        {
            Assert.That(Sync.ExtensionValid(Owner, false, 1f, -1f, 1f, Sync.MaxEngineRpm), Is.True, "有人の上限");
            Assert.That(Sync.ExtensionValid(Owner, false, 0f, 0f, 0f, Sync.IdleEngineRpm), Is.True, "有人のアイドル");
            Assert.That(Sync.ExtensionValid(Sync.NoPlayer, false, 0f, 0f, 0f, 0f), Is.True, "無人は4値とも0");
            Assert.That(Sync.ExtensionValid(Sync.NoPlayer, true, 0f, 0f, 0f, 0f), Is.True, "無人の停止");
            Assert.That(Sync.ExtensionValid(Owner, true, 0f, 0f, 0f, Sync.IdleEngineRpm), Is.True, "有人の停止は中立とアイドル");
        }

        [Test]
        public void 拡張値だけが壊れていても基本状態の判定は変わらず拡張値だけが無効になる()
        {
            // RF-08：基本状態と適用済みの番号は受け付け、入力予測と回転数の音だけを止める。
            Assert.That(Classify(applied: 4, accepted: 3), Is.EqualTo(Sync.StateUse), "基本状態は使う");
            Assert.That(Sync.ExtensionValid(Owner, false, float.NaN, 0f, 0f, 2000f), Is.False, "スロットル NaN");
            Assert.That(Sync.ExtensionValid(Owner, false, 1.01f, 0f, 0f, 2000f), Is.False, "スロットル範囲外");
            Assert.That(Sync.ExtensionValid(Owner, false, 0f, float.PositiveInfinity, 0f, 2000f), Is.False, "操舵が無限大");
            Assert.That(Sync.ExtensionValid(Owner, false, 0f, 0f, -0.01f, 2000f), Is.False, "ブレーキ範囲外");
            Assert.That(Sync.ExtensionValid(Owner, false, 0f, 0f, 0f, 799f), Is.False, "有人で回転数がアイドル未満");
            Assert.That(Sync.ExtensionValid(Owner, false, 0f, 0f, 0f, 3201f), Is.False, "回転数が上限超え");
            Assert.That(Sync.ExtensionValid(Owner, false, 0f, 0f, 0f, float.NaN), Is.False, "回転数 NaN");
            Assert.That(Sync.ExtensionValid(Sync.NoPlayer, false, 0.5f, 0f, 0f, 0f), Is.False, "無人の入力は送らない決まり");
            Assert.That(Sync.ExtensionValid(Sync.NoPlayer, false, 0f, 0f, 0f, Sync.IdleEngineRpm), Is.False, "無人の回転数");
            Assert.That(Sync.ExtensionValid(Owner, true, 0.5f, 0f, 0f, Sync.IdleEngineRpm), Is.False, "停止の印に操作が残っている");
            Assert.That(Sync.ExtensionValid(Owner, true, 0f, 0f, 0f, 2000f), Is.False, "停止の印で回転数がアイドルでない");
        }

        [Test]
        public void 表示用回転数はスロットルとブレーキと左右の速さの大きい方から800から3200で求める()
        {
            Assert.That(Sync.PresentationEngineRpm(1f, 0f, 0f, 0f, 4f), Is.EqualTo(3200f).Within(1e-4f), "踏み始め");
            Assert.That(Sync.PresentationEngineRpm(-1f, 0f, 0f, 0f, 4f), Is.EqualTo(3200f).Within(1e-4f), "後退も絶対値");
            Assert.That(Sync.PresentationEngineRpm(0.5f, 0.5f, 0f, 0f, 4f), Is.EqualTo(1400f).Within(1e-4f), "ブレーキで下がる");
            Assert.That(Sync.PresentationEngineRpm(0f, 0f, 4f, 4f, 4f), Is.EqualTo(3200f).Within(1e-4f), "速度由来");
            Assert.That(Sync.PresentationEngineRpm(0f, 0f, 6f, 2f, 4f), Is.EqualTo(3200f).Within(1e-4f), "旋回は左右の平均");
            Assert.That(Sync.PresentationEngineRpm(0.25f, 0f, 2f, 2f, 4f), Is.EqualTo(2000f).Within(1e-4f), "大きい方を取る");
            Assert.That(Sync.PresentationEngineRpm(0f, 0f, 0f, 0f, 4f), Is.EqualTo(800f).Within(1e-4f), "アイドル");
            Assert.That(Sync.PresentationEngineRpm(float.NaN, float.NaN, float.NaN, 0f, 0f), Is.EqualTo(800f).Within(1e-4f), "壊れた値はアイドル");
        }

        [Test]
        public void 観戦側の回転数は期限を過ぎたら捨て停止の印では期限を当てない()
        {
            Assert.That(Sync.EngineRpmUsable(true, false, 0.35f, Interval, 0.25f), Is.True, "送る間隔と外挿上限の境目");
            Assert.That(Sync.EngineRpmUsable(true, false, 0.36f, Interval, 0.25f), Is.False, "期限切れ");
            Assert.That(Sync.EngineRpmUsable(true, true, 100f, Interval, 0.25f), Is.True, "停止の印は1回だけ届く");
            Assert.That(Sync.EngineRpmUsable(false, true, 0f, Interval, 0.25f), Is.False, "拡張値が壊れている");
        }

        [Test]
        public void 適用済みの番号は形式と一組で見て未送信の既定値と受理済みより古い番号を使わず保留にもしない()
        {
            const int unknown = YakimaTankResetController.Unknown;
            Assert.That(Classify(applied: unknown, accepted: unknown), Is.EqualTo(Sync.StateReject), "オーナーが一度も送っていない既定値");
            Assert.That(Classify(applied: 0, accepted: unknown), Is.EqualTo(Sync.StateUse), "初めて受ける初期基準");
            Assert.That(Classify(applied: 4, accepted: 3), Is.EqualTo(Sync.StateUse), "R が届く前に届いた新しい番号");
            Assert.That(Classify(applied: 2, accepted: 3, sendTime: 100f), Is.EqualTo(Sync.StateReject), "送った時刻が新しくても受理済みより古い番号");
            Assert.That(Classify(applied: 2, accepted: 3, sender: Other), Is.EqualTo(Sync.StateReject), "ほかの人が送った古い番号は保留にもしない");
        }

        [Test]
        public void 有限でない値の状態は使わない()
        {
            Assert.That(Classify(position: new Vector3(float.NaN, 0f, 0f)), Is.EqualTo(Sync.StateReject), "位置の NaN");
            Assert.That(Classify(velocity: new Vector3(0f, float.PositiveInfinity, 0f)), Is.EqualTo(Sync.StateReject), "速度の無限大");
            Assert.That(Classify(angular: new Vector3(0f, 0f, float.NaN)), Is.EqualTo(Sync.StateReject), "角速度の NaN");
            Assert.That(Classify(rotation: new Quaternion(float.NaN, 0f, 0f, 1f)), Is.EqualTo(Sync.StateReject), "回転の NaN");
            Assert.That(Classify(sendTime: float.NaN), Is.EqualTo(Sync.StateReject), "時刻の NaN");
            Assert.That(Classify(sendTime: float.PositiveInfinity), Is.EqualTo(Sync.StateReject), "時刻の正の無限大");
            Assert.That(Classify(sendTime: float.PositiveInfinity, sender: Other), Is.EqualTo(Sync.StateReject), "保留にもしない");
            Assert.That(Classify(sendTime: float.NegativeInfinity, lastUsed: float.NegativeInfinity), Is.EqualTo(Sync.StateReject), "時刻の負の無限大");
            Assert.That(Classify(sendTime: float.MaxValue), Is.EqualTo(Sync.StateUse), "有限の上限ちょうど");
        }

        [Test]
        public void 車体の世代は同じ人が送った標本の中でだけ戻りを弾き別の人の低い世代は使う()
        {
            Assert.That(Classify(epoch: 5, acceptedSender: Owner, acceptedEpoch: 5), Is.EqualTo(Sync.StateUse), "同じ世代");
            Assert.That(Classify(epoch: 6, acceptedSender: Owner, acceptedEpoch: 5), Is.EqualTo(Sync.StateUse), "次の世代");
            Assert.That(Classify(epoch: 4, acceptedSender: Owner, acceptedEpoch: 5, sendTime: 100f), Is.EqualTo(Sync.StateReject), "時刻が新しくても戻った世代");
            Assert.That(Classify(epoch: 4, acceptedSender: Other, acceptedEpoch: 5, sender: Other), Is.EqualTo(Sync.StateReject), "前のオーナーの戻った世代は保留にもしない");
            Assert.That(Classify(epoch: 1, acceptedSender: Other, acceptedEpoch: 5), Is.EqualTo(Sync.StateUse), "今のオーナーの状態を正とする");
            Assert.That(Classify(epoch: 0), Is.EqualTo(Sync.StateUse), "初めて受ける世代 0");
            Assert.That(Classify(epoch: -1), Is.EqualTo(Sync.StateReject), "負の世代は初めてでも使わない");
        }

        [Test]
        public void 所有権を取ったときの世代は引き継いだ世代と自分が送った世代のどちらよりも進む()
        {
            Assert.That(Sync.NextOwnerEpoch(5, 0), Is.EqualTo(6), "引き継いだ世代の次");
            Assert.That(Sync.NextOwnerEpoch(1, 5), Is.EqualTo(6), "自分が前に送った世代の次");
            Assert.That(Sync.NextOwnerEpoch(0, 0), Is.EqualTo(1), "何も受けず送ってもいない");
        }

        [Test]
        public void 入力予測は表示する時刻が標本から外挿の上限を過ぎるまでの標本でだけ始める()
        {
            Assert.That(Sync.PredictionFresh(10f, 10.1f, 0.25f), Is.True, "表示する時刻より新しい");
            Assert.That(Sync.PredictionFresh(10.25f, 10f, 0.25f), Is.True, "上限ちょうど");
            Assert.That(Sync.PredictionFresh(10.26f, 10f, 0.25f), Is.False, "上限を過ぎた");
            Assert.That(Sync.PredictionFresh(10.01f, 10f, -1f), Is.False, "負の上限は 0 とみなす");
        }

        [Test]
        public void 回転の大きさが1から離れた状態は使わない()
        {
            Assert.That(Classify(rotation: new Quaternion(0f, 0f, 0f, 1.5f)), Is.EqualTo(Sync.StateReject));
            Assert.That(Classify(rotation: new Quaternion(0f, 0f, 0f, 1.005f)), Is.EqualTo(Sync.StateUse), "丸めの範囲");
        }

        [Test]
        public void 位置と速さと角速度が上限を超えた状態は使わない()
        {
            Assert.That(Classify(position: new Vector3(0f, 0f, 100001f)), Is.EqualTo(Sync.StateReject), "位置");
            Assert.That(Classify(position: new Vector3(-100000f, 0f, 0f)), Is.EqualTo(Sync.StateUse), "位置の上限ちょうど");
            Assert.That(Classify(velocity: new Vector3(0f, 0f, 100.1f)), Is.EqualTo(Sync.StateReject), "速さ");
            Assert.That(Classify(angular: new Vector3(0f, 20.1f, 0f)), Is.EqualTo(Sync.StateReject), "角速度");
        }

        [Test]
        public void 前に使った状態より新しくない状態は使わない()
        {
            Assert.That(Classify(sendTime: 9f, lastUsed: 9f), Is.EqualTo(Sync.StateReject), "同じ時刻");
            Assert.That(Classify(sendTime: 8f, lastUsed: 9f), Is.EqualTo(Sync.StateReject), "古い時刻");
            Assert.That(Classify(sendTime: 8f, lastUsed: 9f, sender: Other), Is.EqualTo(Sync.StateReject), "保留にもしない");
            Assert.That(Classify(sendTime: -5f, lastUsed: float.NegativeInfinity), Is.EqualTo(Sync.StateUse), "まだ使っていなければ負の時刻も使う");
        }

        [Test]
        public void 表示する時刻の前後の状態を選ぶ()
        {
            float[] times = { 1f, 1.1f, 1.2f, 0f };
            Assert.That(Sync.FindSegment(times, 3, 1.05f), Is.EqualTo(0));
            Assert.That(Sync.FindSegment(times, 3, 1.1f), Is.EqualTo(1));
            Assert.That(Sync.FindSegment(times, 3, 0.5f), Is.EqualTo(-1), "最初より前");
            Assert.That(Sync.FindSegment(times, 3, 1.3f), Is.EqualTo(2), "最新より後");
        }

        [Test]
        public void エルミート補間は両端で状態と一致し間で速度に沿う()
        {
            var p0 = new Vector3(0f, 0f, 0f);
            var p1 = new Vector3(0f, 0f, 1f);
            var v = new Vector3(0f, 0f, 10f);
            Assert.That(Vector3.Distance(Sync.Hermite(p0, v, 0f, p1, v, 0.1f, 0f), p0), Is.LessThan(1e-5f));
            Assert.That(Vector3.Distance(Sync.Hermite(p0, v, 0f, p1, v, 0.1f, 0.1f), p1), Is.LessThan(1e-5f));
            Assert.That(Vector3.Distance(Sync.Hermite(p0, v, 0f, p1, v, 0.1f, 0.05f), new Vector3(0f, 0f, 0.5f)), Is.LessThan(1e-5f), "等速なら直線の上");

            // 両端の速度が 0 なら、真ん中で半分、4 分の 1 では半分より手前（速度に沿って滑らかに動き出す）。
            Vector3 quarter = Sync.Hermite(p0, Vector3.zero, 0f, p1, Vector3.zero, 1f, 0.25f);
            Assert.That(quarter.z, Is.LessThan(0.25f));
            Assert.That(Sync.Hermite(p0, Vector3.zero, 0f, p1, Vector3.zero, 1f, 0.5f).z, Is.EqualTo(0.5f).Within(1e-5f));
        }

        [Test]
        public void 姿勢は球面線形補間する()
        {
            Quaternion r0 = Quaternion.Euler(0f, 0f, 0f);
            Quaternion r1 = Quaternion.Euler(0f, 90f, 0f);
            Assert.That(Quaternion.Angle(Sync.SlerpBetween(r0, 0f, r1, 1f, 0.5f), Quaternion.Euler(0f, 45f, 0f)), Is.LessThan(0.01f));
            Assert.That(Quaternion.Angle(Sync.SlerpBetween(r0, 0f, r1, 1f, 2f), r1), Is.LessThan(0.01f), "範囲の外は端で止める");
        }

        [Test]
        public void 先読みは上限まで速度で進み上限を超えるとそれ以上動かない()
        {
            var position = new Vector3(0f, 0f, 0f);
            var velocity = new Vector3(0f, 0f, 4f);
            Assert.That(Sync.ExtrapolatePosition(position, velocity, 0.1f, 0.25f).z, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(Sync.ExtrapolatePosition(position, velocity, 0.25f, 0.25f).z, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(Sync.ExtrapolatePosition(position, velocity, 3f, 0.25f).z, Is.EqualTo(1f).Within(1e-5f), "上限の先");

            var angular = new Vector3(0f, 90f * Mathf.Deg2Rad, 0f);
            Assert.That(Quaternion.Angle(Sync.ExtrapolateRotation(Quaternion.identity, angular, 0.1f, 0.25f), Quaternion.Euler(0f, 9f, 0f)), Is.LessThan(0.01f));
            Assert.That(Quaternion.Angle(Sync.ExtrapolateRotation(Quaternion.identity, angular, 3f, 0.25f), Quaternion.Euler(0f, 22.5f, 0f)), Is.LessThan(0.01f), "上限の先");
        }

        private static float[] _times;
        private static Vector3[] _positions;
        private static Quaternion[] _rotations;
        private static Vector3[] _velocities;
        private static Vector3[] _angulars;
        private static bool[] _stops;
        private static float[] _throttles;
        private static float[] _steers;
        private static float[] _brakes;
        private static float[] _engineRpms;
        private static bool[] _extensionValid;

        private static int History(params (float time, float z, bool stop)[] states)
        {
            _times = new float[Sync.HistorySize];
            _positions = new Vector3[Sync.HistorySize];
            _rotations = new Quaternion[Sync.HistorySize];
            _velocities = new Vector3[Sync.HistorySize];
            _angulars = new Vector3[Sync.HistorySize];
            _stops = new bool[Sync.HistorySize];
            _throttles = new float[Sync.HistorySize];
            _steers = new float[Sync.HistorySize];
            _brakes = new float[Sync.HistorySize];
            _engineRpms = new float[Sync.HistorySize];
            _extensionValid = new bool[Sync.HistorySize];
            int count = 0;
            foreach (var state in states)
            {
                count = Sync.PushHistory(_times, _positions, _rotations, _velocities, _angulars, _stops,
                    _throttles, _steers, _brakes, _engineRpms, _extensionValid, count,
                    state.time, new Vector3(0f, 0f, state.z), Quaternion.identity, new Vector3(0f, 0f, 1f), Vector3.zero, state.stop,
                    state.time, -state.time * 0.1f, 0.5f, 800f + state.time, state.time % 2f == 0f);
            }

            return count;
        }

        [Test]
        public void 表示する位置は前後の状態の補間で最新より後は先読みし停止の印があればぴったり置く()
        {
            int count = History((1f, 0f, false), (2f, 1f, false));
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 1.5f, 0.25f).z, Is.EqualTo(0.5f).Within(1e-4f), "間");
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 0.5f, 0.25f).z, Is.EqualTo(0f).Within(1e-5f), "最初より前は最初の状態");
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 2.1f, 0.25f).z, Is.EqualTo(1.1f).Within(1e-4f), "先読み");
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 5f, 0.25f).z, Is.EqualTo(1.25f).Within(1e-4f), "先読みの上限");

            count = History((1f, 0f, false), (2f, 1f, true));
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 2.1f, 0.25f).z, Is.EqualTo(1f).Within(1e-5f), "停止の印");
            Assert.That(Quaternion.Angle(Sync.SampleRotation(_times, _rotations, _angulars, _stops, count, 2.1f, 0.25f), Quaternion.identity), Is.LessThan(0.01f));
        }

        [Test]
        public void 履歴は8個を超えると古いものから捨てる()
        {
            var states = new (float, float, bool)[10];
            for (int index = 0; index < states.Length; index++)
            {
                states[index] = (index, index, false);
            }

            int count = History(states);
            Assert.That(count, Is.EqualTo(Sync.HistorySize));
            Assert.That(_times[0], Is.EqualTo(2f), "古い 2 つを捨てた");
            Assert.That(_times[Sync.HistorySize - 1], Is.EqualTo(9f));
            Assert.That(_positions[Sync.HistorySize - 1].z, Is.EqualTo(9f), "並んだ配列も同じだけずれる");
            Assert.That(_throttles[0], Is.EqualTo(2f), "拡張値も同じだけずれる");
            Assert.That(_engineRpms[Sync.HistorySize - 1], Is.EqualTo(809f), "回転数も標本と一組");
            Assert.That(_extensionValid[0], Is.True, "拡張値の有効性も標本と一組");
        }

        [Test]
        public void 世代が変わると履歴を捨てる()
        {
            Assert.That(Sync.KeepHistory(3, 3, 5), Is.EqualTo(5));
            Assert.That(Sync.KeepHistory(4, 3, 5), Is.EqualTo(0));
        }

        [Test]
        public void 補間と接触は同じ履歴を別の時刻で読み予測値を履歴へ戻さない()
        {
            int count = History((10f, 0f, false), (10.1f, 0.1f, false));
            // 補間は表示する時刻（最新より前）、接触は今の時刻（最新より後を上限まで進める）。
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 10.05f, 0.25f).z,
                Is.EqualTo(0.05f).Within(1e-4f), "補間");
            Assert.That(Sync.ContactPosition(_positions[count - 1], _velocities[count - 1], false, 0.2f, 0.25f).z,
                Is.EqualTo(0.3f).Within(1e-5f), "接触は今の時刻まで進める");
            Assert.That(_positions[count - 1].z, Is.EqualTo(0.1f).Within(1e-5f), "予測値で履歴の標本を書き換えない");
            Assert.That(_times[count - 1], Is.EqualTo(10.1f).Within(1e-5f), "標本の時刻も変えない");
        }

        [Test]
        public void 世代が変わった標本は古い履歴と補間せず新しい標本だけから読む()
        {
            int count = History((10f, 0f, false), (10.1f, 0.1f, false));
            int kept = Sync.KeepHistory(4, 3, count);
            Assert.That(kept, Is.EqualTo(0), "世代が変われば古い履歴を捨てる");
            count = Sync.PushHistory(_times, _positions, _rotations, _velocities, _angulars, _stops,
                _throttles, _steers, _brakes, _engineRpms, _extensionValid, kept,
                10.2f, new Vector3(0f, 0f, 5f), Quaternion.identity, Vector3.zero, Vector3.zero, true,
                0f, 0f, 0f, Sync.IdleEngineRpm, true);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, 10.15f, 0.25f).z,
                Is.EqualTo(5f).Within(1e-5f), "古い世代の位置へ補間しない");
        }

        [Test]
        public void 代わりの表示時刻は新しい状態が届かなくても今の時刻とともに進む()
        {
            // ClientSim のように SimulationTime の時間軸が違う（遅れが範囲の外）と、今の時刻から送る間隔の 2 倍を引く。
            Assert.That(Sync.DisplayTime(0.5f, 10f, Interval), Is.EqualTo(9.8f).Within(1e-5f));
            Assert.That(Sync.DisplayTime(0.5f, 11f, Interval), Is.EqualTo(10.8f).Within(1e-5f), "今の時刻とともに進む");
            Assert.That(Sync.DisplayTime(10.5f, 10f, Interval), Is.EqualTo(9.8f).Within(1e-5f), "未来の SimulationTime も使わない");
            Assert.That(Sync.DisplayTime(9.7f, 10f, Interval), Is.EqualTo(9.7f).Within(1e-5f), "遅れが範囲の内なら SimulationTime");
        }

        [Test]
        public void 代わりの表示時刻で最後の停止の状態まで再生し届かないまま上限を超えると先読みを止める()
        {
            int count = History((10f, 0f, false), (10.1f, 0.1f, true));
            float display = Sync.DisplayTime(0f, 10.4f, Interval);
            Assert.That(display, Is.GreaterThan(10.1f), "最後の停止の状態の時刻に届く");
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, display, 0.25f).z, Is.EqualTo(0.1f).Within(1e-5f));

            count = History((10f, 0f, false), (10.1f, 0.1f, false));
            float late = Sync.DisplayTime(0f, 20f, Interval);
            Assert.That(Sync.SamplePosition(_times, _positions, _velocities, _stops, count, late, 0.25f).z, Is.EqualTo(0.35f).Within(1e-4f), "先読みの上限で止まる");
        }

        [Test]
        public void 保留は送った人ごとに最新の1つで別の人の状態では消えずあふれたら一番前に受けたものを捨てる()
        {
            var senders = new int[Sync.HoldSize];
            var received = new float[Sync.HoldSize];
            var times = new float[Sync.HoldSize];
            int count = 0;

            int Store(int sender, float time, float now)
            {
                int index = Sync.StoreHold(senders, received, times, count, sender, time, now);
                if (index >= 0)
                {
                    senders[index] = sender;
                    received[index] = now;
                    times[index] = time;
                    count = Mathf.Max(count, index + 1);
                }

                return index;
            }

            int first = Store(Other, 5f, 100f);
            Assert.That(Store(Other, 4f, 100.1f), Is.EqualTo(-1), "同じ人の古い状態では置き換えない");
            Assert.That(Store(Other, 6f, 100.2f), Is.EqualTo(first), "同じ人の新しい状態で置き換える");
            Assert.That(Store(3, 7f, 100.3f), Is.Not.EqualTo(first), "別の人の状態は別に持つ");
            Store(4, 8f, 100.4f);
            Store(5, 9f, 100.5f);
            Assert.That(count, Is.EqualTo(Sync.HoldSize));
            Assert.That(Store(6, 10f, 100.6f), Is.EqualTo(first), "あふれたら一番前に受けた人（2 は 100.2 に受け直した後も一番前）");
        }

        [Test]
        public void 所有権が移ったら新しいオーナーの保留を選びほかの人の保留は残す()
        {
            // A → B → C と続けて移り、C の状態・B への通知・C への通知の順に届く。
            const int b = 2;
            const int c = 3;
            var senders = new[] { c, 0, 0, 0 };
            var received = new[] { 100f, 0f, 0f, 0f };
            var times = new[] { 50f, 0f, 0f, 0f };

            Assert.That(Sync.FindHold(senders, 1, b), Is.EqualTo(-1), "B への通知では C の状態を使わない");
            int index = Sync.FindHold(senders, 1, c);
            Assert.That(index, Is.EqualTo(0), "C の保留は残っている");
            Assert.That(Sync.HoldUsable(times[index], received[index], 100.5f, 40f, 0, 0), Is.True, "C への通知で使う");
        }

        [Test]
        public void 使った最新の状態より新しくない保留と期限を過ぎた保留は使わない()
        {
            Assert.That(Sync.HoldUsable(50f, 100f, 100.5f, 50f, 0, 0), Is.False, "使った状態と同じ時刻");
            Assert.That(Sync.HoldUsable(49f, 100f, 100.5f, 50f, 0, 0), Is.False, "使った状態より古い");
            Assert.That(Sync.HoldUsable(51f, 100f, 100f + Sync.HoldLifetime + 0.01f, 50f, 0, 0), Is.False, "受けてから期限を過ぎた");
            Assert.That(Sync.HoldUsable(51f, 100f, 100f + Sync.HoldLifetime, 50f, 0, 0), Is.True, "期限ちょうど");
        }

        [Test]
        public void 保留した後により新しい適用済みの番号を受けていれば所有権が移ってもその保留を使わない()
        {
            Assert.That(Sync.HoldUsable(51f, 100f, 100.5f, 50f, 2, 3), Is.False, "保留した番号が受理済みより古い");
            Assert.That(Sync.HoldUsable(51f, 100f, 100.5f, 50f, 3, 3), Is.True, "受理済みと同じ番号");
        }

        [Test]
        public void 動いているとみなすのは速さか旋回の速さか運転の入力があるとき()
        {
            Assert.That(Sync.IsMoving(0.04f, 1.9f, false), Is.False);
            Assert.That(Sync.IsMoving(0.05f, 0f, false), Is.True, "速さ");
            Assert.That(Sync.IsMoving(0f, 2f, false), Is.True, "旋回の速さ");
            Assert.That(Sync.IsMoving(0f, 0f, true), Is.True, "入力");
        }

        [Test]
        public void 動いている間は送る間隔ごとに送る()
        {
            Assert.That(Sync.DecideSend(true, 0f, false, 0.05f, Interval, false, false, false), Is.EqualTo(Sync.SendNone));
            Assert.That(Sync.DecideSend(true, 0f, false, 0.1f, Interval, false, false, false), Is.EqualTo(Sync.SendMoving));
        }

        [Test]
        public void 止まって一定の時間で停止の印を1回送りその後は送らない()
        {
            Assert.That(Sync.DecideSend(false, 0.3f, false, 0.1f, Interval, false, false, false), Is.EqualTo(Sync.SendMoving), "止まりかけの間は間隔ごと");
            Assert.That(Sync.DecideSend(false, Sync.StopDelay, false, 0.05f, Interval, false, false, false), Is.EqualTo(Sync.SendStop));
            Assert.That(Sync.DecideSend(false, 5f, true, 3f, Interval, false, false, false), Is.EqualTo(Sync.SendNone), "停止を送った後");
        }

        [Test]
        public void 止まった状態から動き出したらすぐに送る()
        {
            Assert.That(Sync.DecideSend(true, 0f, true, 0.01f, Interval, false, false, false), Is.EqualTo(Sync.SendMoving));
        }

        [Test]
        public void 詰まっている間は送らず解けたら最新を1回送り停止の印を落とさない()
        {
            Assert.That(Sync.DecideSend(true, 0f, false, 1f, Interval, false, true, true), Is.EqualTo(Sync.SendNone), "詰まっている");
            Assert.That(Sync.DecideSend(true, 0f, false, 0.01f, Interval, false, false, true), Is.EqualTo(Sync.SendMoving), "解けたら間隔を待たない");
            Assert.That(Sync.DecideSend(false, 5f, true, 0.01f, Interval, false, false, true), Is.EqualTo(Sync.SendStop), "止まっていれば停止の印のまま");
        }

        [Test]
        public void デバッグUIの同期の文字はオーナーなら送った回数と要求した回数と接触と送った大きさを出しオーナー以外なら最新の状態の古さを出す()
        {
            Assert.That(YakimaTankDebugPanel.SyncSummary(true, 3, true, 3, 2, -1f, 9.96f, 10f, 0, 2, 1, 70, 45, 30),
                Is.EqualTo("OWNER\nOwner 3 (you)\nDriver 3\nEpoch 2\nSent/s 10.0  Req/s 10.0\nContact 2  Stale 1\nBytes 70/45/30\nRejected 0"));
            Assert.That(YakimaTankDebugPanel.SyncSummary(false, 3, false, Sync.NoPlayer, 2, 0.123f, 0f, 0f, 4, 2, 1, 70, 45, 30),
                Is.EqualTo("REMOTE\nOwner 3\nDriver -\nEpoch 2\nAge 0.12\nRejected 4"), "オーナー以外は接触を計算せず送らないので出さない");
            Assert.That(YakimaTankDebugPanel.SyncSummary(false, 3, false, Sync.NoPlayer, 0, -1f, 0f, 0f, 0, 0, 0, 0, 0, 0), Does.Contain("Age -"), "まだ状態を受けていない");
            Assert.That(YakimaTankDebugPanel.SyncSummary(true, 3, true, 3, 2, -1f, 0f, 0f, 0, 0, 0, 70, -1, -1), Does.Contain("\nBytes 70/-/-\n"), "武器や生存の状態の部品がない");
        }

        [Test]
        public void 表示用の速度はオーナー以外では最新の受けた状態の値を返す()
        {
            var velocity = new Vector3(1f, 0f, 3f);
            Assert.That(Sync.DisplayVelocity(true, velocity, false, 9.8f, 10f, 0.25f), Is.EqualTo(velocity), "表示が最新の状態より前（ふつう）でも最新の値");
            Assert.That(Sync.DisplayVelocity(true, velocity, false, 10.25f, 10f, 0.25f), Is.EqualTo(velocity), "先読みの上限ちょうど");
        }

        [Test]
        public void 表示用の速度は止まった印と先読みの上限を過ぎた後と状態がないときは0()
        {
            var velocity = new Vector3(1f, 0f, 3f);
            Assert.That(Sync.DisplayVelocity(true, velocity, true, 9.8f, 10f, 0.25f), Is.EqualTo(Vector3.zero), "止まった印");
            Assert.That(Sync.DisplayVelocity(true, velocity, false, 10.3f, 10f, 0.25f), Is.EqualTo(Vector3.zero), "表示も止まっている");
            Assert.That(Sync.DisplayVelocity(false, velocity, false, 9.8f, 10f, 0.25f), Is.EqualTo(Vector3.zero), "状態をまだ受けていない");
        }

        // ---- 入力予測（#41 段階2、表示の外挿区間だけ） ----

        private static Vector3 PredictPosition(Vector3 velocity, float throttle, float steer = 0f, float brake = 0f,
            float elapsed = 0.25f, float maxExtrapolation = 0.25f, Vector3 angular = default, Quaternion? rotation = null)
        {
            return Sync.PredictPosition(Vector3.zero, rotation ?? Quaternion.identity, velocity, angular,
                throttle, steer, brake, elapsed, maxExtrapolation,
                20000f, 12000f, 60000f, 20000f, 10f, 4f, 0.5f, 30f, 90f);
        }

        private static Vector3 PredictVelocity(Vector3 velocity, float throttle, float steer = 0f, float brake = 0f,
            float elapsed = 0.25f, float maxExtrapolation = 0.25f)
        {
            return Sync.PredictVelocity(Quaternion.identity, velocity, Vector3.zero,
                throttle, steer, brake, elapsed, maxExtrapolation,
                20000f, 12000f, 60000f, 20000f, 10f, 4f, 0.5f, 30f, 90f);
        }

        [Test]
        public void 入力予測は止まった所からスロットルで加速し後退では逆へ進む()
        {
            // 駆動の加速は 12000 / 0.5 / 20000 = 1.2 m/s²。0.25 秒で距離は 0.0375 m。
            Assert.That(PredictPosition(Vector3.zero, 1f).z, Is.EqualTo(0.0375f).Within(1e-4f), "前進");
            Assert.That(PredictPosition(Vector3.zero, -1f).z, Is.EqualTo(-0.0375f).Within(1e-4f), "後退");
            Assert.That(PredictVelocity(Vector3.zero, 1f).z, Is.EqualTo(0.3f).Within(1e-4f), "終わりの速さ");
            Assert.That(PredictPosition(new Vector3(0f, 0f, 4f), 1f).z, Is.GreaterThan(1f), "等速外挿より進む");
        }

        [Test]
        public void 入力予測はブレーキと反対向き入力と中立で既存の制動の式どおりに減速する()
        {
            var moving = new Vector3(0f, 0f, 4f);
            Assert.That(PredictVelocity(moving, 0f, brake: 1f).z, Is.EqualTo(2.5f).Within(1e-3f), "ブレーキ入力");
            Assert.That(PredictVelocity(moving, -1f).z, Is.EqualTo(2.5f).Within(1e-3f), "反対向き入力はまず止める");
            Assert.That(PredictVelocity(moving, 0f).z, Is.EqualTo(3.5f).Within(1e-3f), "中立は停止中のブレーキ");
            // 旋回では速度ベクトルが新しい向きへ回るので z 成分は減るが、速さ自体は変わらない
            // （停止中のブレーキはスロットル・操舵とも中立のときだけ。CalculateBrakeTorque）。
            Vector3 steering = PredictVelocity(moving, 0f, steer: 1f);
            Assert.That(steering.magnitude, Is.EqualTo(4f).Within(1e-4f), "旋回だけでは停止中のブレーキを掛けない");
            Assert.That(steering.z, Is.LessThan(4f), "向きが回った分だけ z 成分は減る");
        }

        [Test]
        public void 制動だけでは逆向きに走り出さず反対向き入力では止まった後に入力の向きへ出る()
        {
            Assert.That(PredictVelocity(new Vector3(0f, 0f, 1f), 0f, brake: 1f, elapsed: 1f, maxExtrapolation: 1f).z,
                Is.EqualTo(0f).Within(1e-4f), "ブレーキだけ");
            Assert.That(PredictPosition(new Vector3(0f, 0f, 1f), 0f, brake: 1f, elapsed: 1f, maxExtrapolation: 1f).z,
                Is.EqualTo(1f / 12f).Within(0.01f), "止まるまでの距離");
            float reversed = PredictVelocity(new Vector3(0f, 0f, 4f), -1f, elapsed: 1f, maxExtrapolation: 1f).z;
            Assert.That(reversed, Is.LessThan(0f).And.GreaterThan(-0.5f), "止まった後に後退へ出る");
        }

        [Test]
        public void 入力予測は最高速度を超えて加速せず上限を過ぎたら表示速度を0にする()
        {
            Assert.That(PredictVelocity(new Vector3(0f, 0f, 9.9f), 1f).z, Is.EqualTo(10f).Within(1e-3f), "最高速度で止める");
            Assert.That(PredictPosition(new Vector3(0f, 0f, 9.9f), 1f).z, Is.LessThan(2.5f), "最高速度のままの距離を超えない");
            Assert.That(PredictVelocity(new Vector3(0f, 0f, 4f), 1f, elapsed: 0.3f), Is.EqualTo(Vector3.zero), "外挿上限の先");
            Assert.That(PredictPosition(Vector3.zero, 1f, elapsed: 3f).z,
                Is.EqualTo(PredictPosition(Vector3.zero, 1f, elapsed: 0.25f).z).Within(1e-5f), "位置は上限で凍る");
        }

        [Test]
        public void 入力予測の旋回は操舵で角加速度の分だけ進み中立では受けた旋回を保つ()
        {
            Quaternion turned = Sync.PredictRotation(Quaternion.identity, Vector3.zero, 1f, 0.25f, 0.25f, 30f, 90f);
            Assert.That(Quaternion.Angle(turned, Quaternion.Euler(0f, 2.8125f, 0f)), Is.LessThan(0.01f), "平均の旋回で進む");
            Vector3 angular = Sync.PredictAngularVelocity(Quaternion.identity, Vector3.zero, 1f, 0.25f, 0.25f, 30f, 90f);
            Assert.That(angular.y, Is.EqualTo(22.5f * Mathf.Deg2Rad).Within(1e-4f), "終わりの旋回");
            // 目標（30度/秒）へ途中で届く区間は、届いた後の分も積分する（1秒で25度）。
            Quaternion saturated = Sync.PredictRotation(Quaternion.identity, Vector3.zero, 1f, 1f, 1f, 30f, 90f);
            Assert.That(Quaternion.Angle(saturated, Quaternion.Euler(0f, 25f, 0f)), Is.LessThan(0.01f), "飽和区間の平均");

            var spinning = new Vector3(0f, 30f * Mathf.Deg2Rad, 0f);
            Quaternion kept = Sync.PredictRotation(Quaternion.identity, spinning, 0f, 0.25f, 0.25f, 30f, 90f);
            Assert.That(Quaternion.Angle(kept, Quaternion.Euler(0f, 7.5f, 0f)), Is.LessThan(0.01f), "中立では物理の回転を残す");
            Assert.That(Sync.PredictAngularVelocity(Quaternion.identity, spinning, 0f, 0.25f, 0.25f, 30f, 90f),
                Is.EqualTo(spinning), "角速度も保つ");
        }

        [Test]
        public void 入力予測は横と上下の速度とピッチの回転を受け取ったまま保つ()
        {
            Vector3 position = PredictPosition(new Vector3(2f, 1f, 4f), 0f, steer: 1f);
            Assert.That(position.y, Is.EqualTo(0.25f).Within(1e-4f), "上下は等速");
            Assert.That(position.x, Is.GreaterThan(0.5f), "横の速度に、旋回した前向きの分が足る");
            Assert.That(position.z, Is.LessThan(1f).And.GreaterThan(0.99f), "前向きは中間の向きで進む");

            var pitch = new Vector3(1f, 0f, 0f);
            Assert.That(Sync.PredictAngularVelocity(Quaternion.identity, pitch, 0f, 0.25f, 0.25f, 30f, 90f),
                Is.EqualTo(pitch), "ピッチの角速度");
            Quaternion tilted = Sync.PredictRotation(Quaternion.identity, pitch, 0f, 0.25f, 0.25f, 30f, 90f);
            Assert.That(Quaternion.Angle(tilted, Quaternion.Euler(0.25f * Mathf.Rad2Deg, 0f, 0f)), Is.LessThan(0.01f));
        }

        [Test]
        public void 入力予測の値が使えなければ従来の等速外挿へ戻す()
        {
            Vector3 conventional = Sync.ExtrapolatePosition(Vector3.zero, new Vector3(0f, 0f, 4f), 0.25f, 0.25f);
            Vector3 invalid = Sync.PredictPosition(Vector3.zero, Quaternion.identity, new Vector3(0f, 0f, 4f), Vector3.zero,
                float.NaN, 0f, 0f, 0.25f, 0.25f, 20000f, 12000f, 60000f, 20000f, 10f, 4f, 0.5f, 30f, 90f);
            Assert.That(invalid, Is.EqualTo(conventional), "入力が NaN");
            Vector3 noMass = Sync.PredictPosition(Vector3.zero, Quaternion.identity, new Vector3(0f, 0f, 4f), Vector3.zero,
                1f, 0f, 0f, 0.25f, 0.25f, 0f, 12000f, 60000f, 20000f, 10f, 4f, 0.5f, 30f, 90f);
            Assert.That(noMass, Is.EqualTo(conventional), "質量が使えない");
        }

        [Test]
        public void 表示補正は上限で切り大きなずれでは使わず時定数で消える()
        {
            Assert.That(Sync.CorrectionPosition(new Vector3(0.05f, 0f, 0f)).x, Is.EqualTo(0.05f).Within(1e-5f), "小さい差はそのまま");
            Assert.That(Sync.CorrectionPosition(new Vector3(0.5f, 0f, 0f)).magnitude,
                Is.EqualTo(Sync.CorrectionMaxPosition).Within(1e-5f), "中くらいは上限まで");
            Assert.That(Sync.CorrectionPosition(new Vector3(1f, 0f, 0f)), Is.EqualTo(Vector3.zero), "大きなずれは基準へ戻す");
            Assert.That(Quaternion.Angle(Sync.CorrectionRotation(Quaternion.Euler(0f, 10f, 0f)), Quaternion.identity),
                Is.EqualTo(Sync.CorrectionMaxAngle).Within(0.01f), "向きも上限まで");
            Assert.That(Quaternion.Angle(Sync.CorrectionRotation(Quaternion.Euler(0f, 20f, 0f)), Quaternion.identity), Is.LessThan(0.01f), "大きな向きのずれ");
            Assert.That(Sync.CorrectionFactor(0f), Is.EqualTo(1f));
            Assert.That(Sync.CorrectionFactor(Sync.CorrectionResponseSeconds), Is.EqualTo(Mathf.Exp(-1f)).Within(1e-5f));
        }

        [Test]
        public void 止まった後に送った位置か向きから許容値以上ずれたら停止の印を付けて1回送る()
        {
            var position = new Vector3(1f, 0f, 1f);
            Quaternion rotation = Quaternion.Euler(0f, 10f, 0f);
            Assert.That(Sync.HasDrifted(position, rotation, position + new Vector3(0f, 0f, 0.049f), rotation), Is.False);
            // 境い目ちょうどは float の丸めでどちらにも転ぶので、少し越えた所で確かめる。
            Assert.That(Sync.HasDrifted(position, rotation, position + new Vector3(0f, 0f, Sync.DriftDistance + 1e-4f), rotation), Is.True, "位置");
            Assert.That(Sync.HasDrifted(position, rotation, position, Quaternion.Euler(0f, 10.9f, 0f)), Is.False);
            Assert.That(Sync.HasDrifted(position, rotation, position, Quaternion.Euler(0f, 10f + Sync.DriftAngle + 0.01f, 0f)), Is.True, "向き");

            Assert.That(Sync.DecideSend(false, 5f, true, 3f, Interval, true, false, false), Is.EqualTo(Sync.SendStop), "ずれたら停止の印で送る");
        }
    }
}
