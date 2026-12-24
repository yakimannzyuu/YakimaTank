using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Layout = Yakimannzyuu.YakimaTank.Editor.YakimaTankFieldLayout;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>実際のフィールドの 6 つの枠の、Bot の巡回の経路（#6 の B2）。</summary>
    public class YakimaTankFieldPatrolTests
    {
        private sealed class Plan
        {
            public YakimaTankFieldSlot Slot;
            public Vector2[] Points;
            public int LoopStart;

            public bool IsA => Slot.Team == YakimaTankFieldTeam.A;

            public IEnumerable<(Vector2 From, Vector2 To)> Loop => Enumerable.Range(LoopStart, Points.Length - LoopStart)
                .Select(i => (Points[i], Points[i + 1 < Points.Length ? i + 1 : LoopStart]));

            public IEnumerable<(Vector2 From, Vector2 To)> Lead => Enumerable.Range(0, LoopStart + 1).Select(i => (i == 0 ? Slot.Position : Points[i - 1], Points[i]));
        }

        private Layout _layout;
        private Plan[] _plans;

        [SetUp]
        public void SetUp()
        {
            _layout = Layout.CreateDefault();
            _plans = _layout.Slots.Select(slot =>
            {
                Vector2[] points = YakimaTankFieldPatrol.Plan(_layout, slot, out int loopStart);
                return new Plan { Slot = slot, Points = points, LoopStart = loopStart };
            }).ToArray();
            Assert.That(_plans, Has.Length.EqualTo(6), "6 台の枠（判定にならない）");
        }

        [Test]
        public void 六台の最初の目標は互いに10メートル以上離れる()
        {
            for (int i = 0; i < _plans.Length; i++)
            {
                for (int j = i + 1; j < _plans.Length; j++)
                {
                    Assert.That(Vector2.Distance(_plans[i].Points[0], _plans[j].Points[0]), Is.GreaterThan(10f), _plans[i].Slot.Name + " と " + _plans[j].Slot.Name);
                }
            }
        }

        [Test]
        public void Aは時計回りBは反時計回りで両軍の周回路は交わらない()
        {
            foreach (Plan plan in _plans)
            {
                float turn = plan.Loop.Sum(s => s.From.x * s.To.y - s.To.x * s.From.y);
                Assert.That(turn, plan.IsA ? Is.LessThan(0f) : (NUnit.Framework.Constraints.Constraint)Is.GreaterThan(0f), plan.Slot.Name + " の向き");
            }

            foreach (Plan a in _plans.Where(p => p.IsA))
            {
                foreach (Plan b in _plans.Where(p => !p.IsA))
                {
                    foreach ((Vector2 From, Vector2 To) s in a.Loop)
                    {
                        // 周回路の辺は軸に平行なので、太さのない箱どうしの重なりで分かる。
                        Assert.That(b.Loop.Any(t => Touches(s, t)), Is.False, $"{a.Slot.Name} と {b.Slot.Name} の周回路が {s.From}〜{s.To} で交わる");
                    }
                }
            }
        }

        private static bool Touches((Vector2 From, Vector2 To) s, (Vector2 From, Vector2 To) t)
        {
            return Mathf.Max(Mathf.Min(s.From.x, s.To.x), Mathf.Min(t.From.x, t.To.x)) <= Mathf.Min(Mathf.Max(s.From.x, s.To.x), Mathf.Max(t.From.x, t.To.x)) &&
                   Mathf.Max(Mathf.Min(s.From.y, s.To.y), Mathf.Min(t.From.y, t.To.y)) <= Mathf.Min(Mathf.Max(s.From.y, s.To.y), Mathf.Max(t.From.y, t.To.y));
        }

        [Test]
        public void 開始位置から周回路の終わりまで車幅の半分と1メートルの余裕で通さない箱に当たらず走行域を出ない()
        {
            const float margin = Layout.ReferenceVehicleWidth * 0.5f + 1f;
            Rect inner = Rect.MinMaxRect(_layout.DriveArea.xMin + margin, _layout.DriveArea.yMin + margin, _layout.DriveArea.xMax - margin, _layout.DriveArea.yMax - margin);
            foreach (Plan plan in _plans)
            {
                foreach ((Vector2 from, Vector2 to) in plan.Lead.Concat(plan.Loop))
                {
                    Assert.That(inner.Contains(from) && inner.Contains(to), Is.True, $"{plan.Slot.Name} の {from}〜{to} が走行域の端に寄りすぎる");
                    foreach (YakimaTankFieldPiece piece in _layout.Pieces.Where(p => p.Blocks))
                    {
                        Assert.That(Clearance(from, to, piece.Footprint), Is.GreaterThan(margin), $"{plan.Slot.Name} の {from}〜{to} が {piece.Name} に近い");
                    }
                }
            }
        }

        /// <summary>線分から箱までの最短の距離を、10 cm おきの点で測る。箱を余裕の分だけ膨らませて交わりを見ると、角の近くを実際より近いとしてしまう。</summary>
        private static float Clearance(Vector2 from, Vector2 to, Rect box)
        {
            int steps = Mathf.CeilToInt(Vector2.Distance(from, to) / 0.1f);
            return Enumerable.Range(0, steps + 1).Min(i =>
            {
                Vector2 point = Vector2.Lerp(from, to, (float)i / steps);
                return new Vector2(Mathf.Max(box.xMin - point.x, 0f, point.x - box.xMax), Mathf.Max(box.yMin - point.y, 0f, point.y - box.yMax)).magnitude;
            });
        }

        [Test]
        public void どの枠でも開始位置では先頭の点から始まる()
        {
            foreach (Plan plan in _plans)
            {
                Vector3 start = Layout.At(plan.Slot.Position, 0.1f);
                Vector3[] points = plan.Points.Select(p => Layout.At(p, 0f)).ToArray();
                Assert.That(YakimaTankBotDriver.JoinTarget(points, plan.LoopStart, start, start), Is.EqualTo(0), plan.Slot.Name);
            }
        }
    }
}
