using System.Linq;
using UnityEngine;
using Layout = Yakimannzyuu.YakimaTank.Editor.YakimaTankFieldLayout;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// Bot の巡回の経路を、フィールドの寸法・チーム・枠の位置から決める（#6 の B2）。手で点を置かなくてよいように、配置の定数だけから計算する。
    /// 島の周りの通路を 2 車線に分け、A は外側を時計回り、B は内側を反時計回りに走る。向きが逆の車両は、いつも別の車線ですれ違う。
    /// 周回路は枠の X で選ぶ。西の枠は西の島の周り、東の枠は東の島の周り。中央の枠は、A が 2 つの島をまとめた外周、B が西の島の自陣側の半分（狭路を通る）。
    /// B も外周にしないのは、内側の車線の外周が、中央の直線で A の東西の周回路を横切るため。
    /// </summary>
    public static class YakimaTankFieldPatrol
    {
        /// <summary>2 車線の中心の間（m）。試験車の車幅より 2 m 以上広く、外の通路（幅 14 m）で壁からも離れる値。</summary>
        public const float LaneSpacing = 6f;

        private const int LoopCorners = 4;

        /// <summary>
        /// 枠から始まる経路（フィールドの平面の点。x が X、y が Z）。区切りの間の抜け道、自陣の側の車線の順に出て、周回路の角（loopStart から後ろ）を回る。
        /// 先頭を開始位置の真正面にしないのは、10 m 先に区切りがあるため。
        /// </summary>
        public static Vector2[] Plan(Layout layout, YakimaTankFieldSlot slot, out int loopStart)
        {
            bool outer = slot.Team == YakimaTankFieldTeam.A;
            bool north = slot.Position.y > 0f;
            float side = Lane(Layout.IslandOuterX, Layout.DriveWidth * 0.5f, outer);
            float center = Lane(0f, Layout.IslandInnerX, !outer);
            float cross = Lane(Layout.IslandHalfLength, Layout.StartZ - Layout.DividerDistance - Layout.DividerDepth * 0.5f, outer);

            Rect loop = Rect.MinMaxRect(-side, -cross, -center, cross);
            if (slot.Position.x > Layout.StartX * 0.5f)
            {
                loop = Rect.MinMaxRect(center, -cross, side, cross);
            }
            else if (slot.Position.x >= -Layout.StartX * 0.5f)
            {
                loop = outer ? Rect.MinMaxRect(-side, -cross, side, cross) : Rect.MinMaxRect(-side, north ? 0f : -cross, -center, north ? cross : 0f);
            }

            var southWest = new Vector2(loop.xMin, loop.yMin);
            var northWest = new Vector2(loop.xMin, loop.yMax);
            var northEast = new Vector2(loop.xMax, loop.yMax);
            var southEast = new Vector2(loop.xMax, loop.yMin);
            Vector2[] corners = outer ? new[] { southWest, northWest, northEast, southEast } : new[] { southEast, northEast, northWest, southWest };

            // 自陣の側の辺へ入って、その辺の終わりの角から回り始める。
            Vector2 entry = outer ? (north ? northEast : southWest) : (north ? northWest : southEast);
            int first = System.Array.IndexOf(corners, entry);
            Vector2[] rounds = Enumerable.Range(0, LoopCorners).Select(i => corners[(first + i) % LoopCorners]).ToArray();

            // 遠回りにならない抜け道のうち、枠に近い方。
            Vector2[] lead = layout.Passages.Where(p => p.Name.StartsWith(north ? "NorthGap" : "SouthGap")).Select(p => p.Area.center)
                .OrderBy(g => Mathf.RoundToInt((Mathf.Abs(slot.Position.x - g.x) + Mathf.Abs(g.x - entry.x)) * 100f))
                .ThenBy(g => Mathf.Abs(slot.Position.x - g.x)).Take(1)
                .SelectMany(g => new[] { g, new Vector2(g.x, entry.y) }).ToArray();
            loopStart = lead.Length;
            return lead.Concat(rounds).ToArray();
        }

        /// <summary>near から far までの通路の、2 車線のどちらかの中心。</summary>
        private static float Lane(float near, float far, bool farSide)
        {
            return (near + far) * 0.5f + (farSide ? LaneSpacing : -LaneSpacing) * 0.5f;
        }
    }
}
