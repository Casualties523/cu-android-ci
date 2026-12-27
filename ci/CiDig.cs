using UnityEngine;

// 挖方块的移植兼容层。
// 原版"砍墙"只有一条路：Body.Attack 里 Physics2D.RaycastAll(手, 朝向, atk.distance)
// 命中带 BlockGround 标签的碰撞体（每个 Chunk 是一个 CompositeCollider2D）才扣伤害。
// 角色贴在/嵌在方块里时，Box2D 从碰撞体内部发出的射线打不到任何东西 -> 这一击一点伤害都不掉；
// 而"站在软方块上被顶掉"走的是另一条纯数据网格的路（Body 里 standingOn.health<=1 那段），
// 所以会出现"有些能挖、有些一点血都不掉"。
// 这里补一条数据网格兜底：一条 BlockGround 都没打中时，沿挥击方向按网格逐步采样，
// 命中第一格实心方块就直接按同一份伤害调 DamageBlock。
public static class CiDig
{
    public static bool FallbackOn = true;
    public static int Hits;
    public static int Misses;
    public static int Rerouted;
    public static string Last = "-";

    public static void Reset()
    {
        Hits = 0;
        Misses = 0;
        Rerouted = 0;
        Last = "-";
    }

    // 原版挖方块是"命中点 + 朝向*0.05"直接换算格子。命中点经常正好压在两格的交界上，
    // 0.05 的偏移并不总能跨进墙里 -> 算出来的格子是空气（block=0）。
    // 这时伤害记到空气格上：一点血不掉，打击音还换成空气那档（听着就"声音不一样"）。
    // DamageBlockSmart 先核对格子，空了就沿朝向继续探、再找四邻，打到真正的实心格。
    public static void DamageBlockSmart(Vector2 hitPoint, Vector2 dir, float dmg, bool metal)
    {
        try
        {
            WorldGeneration w = WorldGeneration.world;
            if (w == null) return;
            Vector2Int cell = w.WorldToBlockPos(hitPoint + dir * 0.05f);
            ushort b = w.GetBlock(cell);
            if (b != 0)
            {
                w.DamageBlock(cell, dmg, true, metal);
                Last = "cell " + cell.x + "," + cell.y + " id=" + b;
                return;
            }
            for (int i = 1; i <= 3; i++)
            {
                float d = 0.05f + 0.25f * i;
                Vector2Int c2 = w.WorldToBlockPos(hitPoint + dir * d);
                ushort b2 = w.GetBlock(c2);
                if (b2 == 0) continue;
                Rerouted++;
                w.DamageBlock(c2, dmg, true, metal);
                Last = "fwd " + c2.x + "," + c2.y + " id=" + b2 + " d=" + d.ToString("0.00");
                return;
            }
            int[] dxs = { 1, -1, 0, 0 };
            int[] dys = { 0, 0, 1, -1 };
            for (int i = 0; i < 4; i++)
            {
                Vector2Int c3 = new Vector2Int(cell.x + dxs[i], cell.y + dys[i]);
                ushort b3 = w.GetBlock(c3);
                if (b3 == 0) continue;
                Rerouted++;
                w.DamageBlock(c3, dmg, true, metal);
                Last = "near " + c3.x + "," + c3.y + " id=" + b3;
                return;
            }
            Last = "air " + cell.x + "," + cell.y;
            w.DamageBlock(cell, dmg, true, metal);
        }
        catch (System.Exception e) { Last = "err " + e.GetType().Name; }
    }

    public static RaycastHit2D[] RaycastAllOrGrid(Vector2 origin, Vector2 dir, float dist, float dmg, bool metal)
    {
        RaycastHit2D[] hits = Physics2D.RaycastAll(origin, dir, dist);
        try
        {
            if (!FallbackOn) return hits;
            bool hasBlock = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Transform t = hits[i].transform;
                if (t == null) continue;
                if (!t.CompareTag("BlockGround")) continue;
                hasBlock = true;
                break;
            }
            if (hasBlock) return hits;
            WorldGeneration w = WorldGeneration.world;
            if (w == null) return hits;
            float maxD = Mathf.Min(dist, 1.2f);
            Vector2Int lastCell = new Vector2Int(int.MinValue, int.MinValue);
            for (float d = 0.15f; d <= maxD; d += 0.15f)
            {
                Vector2 p = origin + dir * d;
                Vector2Int cell = w.WorldToBlockPos(p);
                if (cell == lastCell) continue;
                lastCell = cell;
                ushort b = w.GetBlock(cell);
                if (b == 0) continue;
                BlockInfo info = w.GetBlockInfo(b);
                if (info == null) continue;
                if (info.health <= 1f) continue;   // 软方块交给原版 standingOn 那条路
                w.DamageBlock(cell, dmg, true, metal);
                WorldGeneration.CreateDamageNumber(p, (int)dmg);
                Hits++;
                Last = "grid " + cell.x + "," + cell.y + " id=" + b
                     + " hp=" + info.health.ToString("0") + " dmg=" + dmg.ToString("0");
                return new RaycastHit2D[0];
            }
            Misses++;
        }
        catch (System.Exception e)
        {
            Last = "err " + e.GetType().Name;
        }
        return hits;
    }
}
