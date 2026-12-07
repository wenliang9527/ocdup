namespace Ocdup.Config;

/// <summary>
/// 权限键名与来源标签的单一真源（批 D2，对齐 OpNames 先例）：此前这批字符串散布四处
/// （RuntimePatchableKeys / TrackedKeys / ConfigTools 的手写 JSON / PermissionGate.Blocked 的
/// setting 名），加键或改文案会漏改其一；来源标签 "(runtime)" 等在 OcdConfig 与测试断言间
/// 也各自手写。键名是「字符串即契约」的 JSON 键，集中后编译期对齐。
/// 非权限类键（interface_cfg/target_cfg/host/port/elf_path/svd_path 等只在 OcdConfig 单文件
/// 出现）刻意不收编——单一文件内的字面量没有漂移面。
/// </summary>
internal static class ConfigKeys
{
    // ── 权限开关键名（ocd.json permissions 块 / set_permissions 运行时补丁共用）──
    internal const string ReadOnly = "read_only";
    internal const string AllowMemoryWrite = "allow_memory_write";
    internal const string AllowFlash = "allow_flash";
    internal const string AllowFlashErase = "allow_flash_erase";
    internal const string AllowExec = "allow_exec";
    internal const string AllowRawCommand = "allow_raw_command";
    internal const string AllowSetPermissions = "allow_set_permissions";
    internal const string FlashMaxBytes = "flash_max_bytes";
    internal const string MemoryReadMaxBytes = "memory_read_max_bytes";
    internal const string DumpMaxBytes = "dump_max_bytes";

    // ── Sources 字典的来源标签（show_config 逐项显示；测试断言也引用这些字面值）──
    internal const string SourceDefault = "(default)";
    internal const string SourceRuntime = "(runtime)";
    internal const string SourceRuntimeTarget = "(runtime via set_target)";
    internal const string SourceEnvReadonly = "env OCD_READONLY";
    internal const string SourceError = "ocd_json_error";
}
