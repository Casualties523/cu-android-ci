/// <summary>
/// 「关闭疼痛大片红」开关的状态位。
///
/// 开关本体挂在游戏自己的设置系统里（Settings.DefaultSettings 里 name = "nopainred"，
/// 分类 Game，位置正好排在 "censorpain"（弱化疼痛表现）前面，所以设置页「游戏」分页里
/// 它就在那一行的上面），默认 false = 红晕照常显示。
///
/// 这里只做一件事：让 PlayerCamera 每帧写 MainPassScreen 的 _Pain 时能被抹成 0。
/// 抹的只有画面：疼痛值本身、心跳音效、呻吟、bonusPass 的色散扭曲全都不动。
///
/// 为什么状态放静态字段而不是去读 Settings：
/// PlayerCamera 每帧都要用，每次 Find 一遍 settings 列表没必要；
/// Settings.LoadSettings() 里的 ApplyAll() 会把每个 Setting 的 apply 调一次（PreRunScript 早期就调），
/// 顺带把这里填上。存档、重置默认都由游戏自己的设置系统负责，不用我们另存一份。
/// </summary>
public static class CuPainRed
{
    public static bool Off;
}
