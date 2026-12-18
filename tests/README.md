# Regression Samples

`samples/demo.c` 是一份包含导出函数、内部函数、libc 调用、字符串和 CRC32 循环的小型 C 库。

`libdemo-x64.so` 与 `libdemo-arm64.so` 由 Zig 0.13.0 交叉编译：

```powershell
zig cc -target x86_64-linux-gnu -shared -fPIC -O2 demo.c -o libdemo-x64.so
zig cc -target aarch64-linux-gnu -shared -fPIC -O2 demo.c -o libdemo-arm64.so
```

## 已验证结果

两个样例均应满足：

- 类型：共享库 `ET_DYN`
- 架构：`x86-64` / `ARM64`
- 动态依赖：`libc.so.6`
- 导入：`malloc`、`snprintf`、`strlen`、`__gmon_start__`
- 导出：`demo_add`、`demo_mul`、`demo_greet`、`demo_crc32`、`demo_score`
- 生成 C 伪代码成功，包含 `demo_greet` 和 `demo_crc32`
- ARM64 与 x86-64 样例的调用树都能解析 `demo_greet → strlen/malloc/snprintf` 的 PLT 导入边
- 未命名静态函数（如 x86-64 样例里的 `hidden_score`）会计入未解析目标，不影响已命名函数之间的边

此外已验证：将 ELF section header 全部移除后，程序仍能通过 `PT_DYNAMIC`、`DT_HASH` 和动态字符串表恢复导入/导出符号。

## PE 回归建议

仓库不附带 Windows 系统 DLL 或其他第三方 PE 二进制文件。可使用你拥有或已获授权的 DLL/EXE 做本地验证；在 Windows 上也可以使用系统自带的 x86/x86-64 `version.dll` 做冒烟测试。

对于常见 x86-64 DLL，应能检查：

- 识别类型为 `PE32+` / `动态链接库 (DLL)`，显示首选 ImageBase、子系统、入口点与 PDB GUID/年龄。
- 解析导入 DLL、按名称或 ordinal 的导入、导出函数以及 `EXPORT` forwarder。
- 从 `.pdata` 恢复未导出的本地函数（`sub_<地址>`），调用树中可见本地函数直接调用和 IAT 导入边。
- 展示 ASLR、DEP/NX、CFG、Stack Cookie、Authenticode 存在性、W^X 与重定位等安全属性。

对于 x86 DLL，额外检查 SafeSEH；对于 `.NET/CLI` DLL/EXE，检查架构是否带 `.NET IL` 或 `.NET 混合模式` 标记，且“调用树”页应提示使用“开始反编译”还原 C#。

## .NET 回归建议

可使用你拥有或已获授权的 Unity Managed DLL 或普通 C# DLL/EXE 做本地验证，例如：

```text
D:\CSG_CODE_Client\CSG_cn_cn\trunk\Project\build\build_Data\Managed\FairyGUI.dll
```

加载后应能检查：

- 概览显示 `PE32` / `动态链接库 (DLL)` / `.NET IL` 或 `.NET 混合模式` 标记，并说明托管程序集可直接还原 C#。
- “调用树”页不解析 IL，只提示点击“开始反编译”生成 C# 代码。
- 点击“开始反编译”无需配置 RetDec，直接生成 `<文件名>.cs`，标签页显示“C# 代码”，内容包含 `using`、命名空间、类型和方法声明，无“IL-only 已跳过”或字节码错误提示。
- 目标 DLL 同目录下的依赖（如 Unity、第三方库）可被自动解析；缺失依赖时仍应尽量输出 C#，并在日志中保留诊断信息。
- `.NET` 程序集不生成 RetDec 的 `.c` / `.dsm` / `.ll` / `.config.json`，输出目录中应只有对应的 `.cs` 文件。
- 混合模式程序集应还原托管 C# 部分，不启动 RetDec。
- 使用 `dist\SoDecompiler\SoDecompiler.exe` 单文件发行版重复以上验证，输出结果应与开发构建一致。

PE 调用图基于指令字节启发式扫描，出现少量“未解析目标”或伪调用属于已知限制；重点确认导出函数、`.pdata` 本地函数和 `malloc`/`free` 等 IAT 导入边能被识别。

也可以在应用内加载任意有授权的原生 PE DLL/EXE，分别执行“开始反编译”和选中单函数“反编译选中函数”，确认输出 C 文件中包含目标函数，输出目录包含 `.c`、`.dsm`、`.ll` 与 `.config.json`。

直接调用 RetDec 验证 PE 输入时，需要保留 `.dll` / `.exe` 扩展名，例如：

```powershell
.\backend\retdec\bin\retdec-decompiler.exe `
  --disable-static-code-detection --cleanup `
  --output "$env:TEMP\sample.c" `
  "C:\path\to\sample.dll"
```

## 手动验证

在应用内加载两个 `.so`，切到“调用树”检查导出函数和 PLT 导入边；再点击“开始反编译”，检查 C 输出页和输出目录中的 `.c`、`.dsm`、`.ll` 文件。

也可以选中一个函数，点击“反编译选中函数”，确认生成的是 decode-only 单函数结果。

也可以直接调用内置后端：

```powershell
.\backend\retdec\bin\retdec-decompiler.exe `
  --disable-static-code-detection --cleanup `
  --output "$env:TEMP\demo.c" `
  .\tests\samples\libdemo-x64.so
```
