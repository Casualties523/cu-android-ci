/// <summary>
/// 「护眼模式」开关的状态位。
///
/// 开关本体挂在游戏自己的设置系统里（Settings.DefaultSettings 里 name = "eyecare"，
/// 分类 Game，位置排在 "nopainred"（关闭疼痛大片红）前面，默认 false）。
///
/// 打开后只做两件事，都是把「刺眼的白/彩」变成「黑，然后自己慢慢变清晰」：
///
///   1. 脑子受损（brainHealth 低）时 DamageScreen 那一下白闪：
///      原版是 `c * nz + 0.2176`，nz 最高能到 ~3.9，等于把画面乘亮三四倍 —— 这就是那道白闪。
///      护眼模式下改成镜像的 `c * (2 - nz)`：同一个滚动噪声，亮多少就暗多少，
///      nz 顶到 2 以上就是纯黑；脑子恢复时 brain→0、nz→1，画面自己一点点清晰回来。
///      色差（AberPass 的 _Intensity）完全不碰，扭曲、暗角、眼伤遮罩也都照旧。
///
///   2. 第 9 层拿到货后 PlayerCamera.CommenceBlinding() 那张全屏图：
///      原版填纯白、顶 1.5 秒、5 秒淡出。护眼模式下填黑，时序一模一样，
///      淡完再把这层图关掉（不留一层 alpha=0 的全屏 Image 常驻吃 raycast）。
///
/// 不动游戏时间、不动任何数值逻辑，纯画面替换。
/// </summary>
public static class CuEyeCare
{
    public static bool On;
}
