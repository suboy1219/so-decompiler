# SO Decompiler

一个面向 Windows 10/11 的 ELF `.so`、PE 原生 `.dll` / `.exe` 与 .NET 程序集（`.dll` / `.exe`）静态分析与反编译桌面工具，也可直接分析腾讯 InjectFix 的 `IFIXPKG1` 热更补丁。

当前版本：`v1.1.1` · [下载最新版](https://github.com/suboy1219/so-decompiler/releases/latest) · [查看全部发布](https://github.com/suboy1219/so-decompiler/releases)

- 拖入 ELF、PE 或 .NET 文件后，可以查看文件结构、依赖、导入导出符号、节区、字符串和安全属性；原生 ELF/PE 可按调用树查看函数关系并调用内置 RetDec 生成 C 伪代码，.NET/CLI 程序集则由内置 ILSpy 引擎还原为 C# 代码。
- 拖入 IFix 补丁则可直接查看被覆盖的方法、IFix IL 和启发式伪 C#。

> 仅用于分析你拥有或已获授权的二进制文件。请遵守目标软件的许可证和当地法律。

![概览](docs/screenshot-overview.png)

![反编译代码](docs/screenshot-code.png)

## 功能

- 原生解析 ELF32/ELF64、小端/大端文件，以及 PE32/PE32+（DLL/EXE/SYS）文件。
- 自动识别 `MZ`/PE 与 ELF 文件头；`.NET/CLI` 程序集会识别托管/IL-only 属性，并支持直接还原 C# 源码。
- 自动识别 `IFIXPKG1` 补丁，解析补丁块、类型表、方法体、异常处理、外部方法、字段和热更映射。
- 内置 IFix 指令表，无需安装或运行 `IFix.exe`；补丁方法可直接查看反汇编 IL 和启发式伪 C#。
- ELF 展示架构、文件类型、ABI、入口点、SHA-256、Build ID、SONAME、RUNPATH/RPATH、`DT_NEEDED`、导入/导出/本地符号、节区、程序段和字符串。
- PE 展示架构、DLL/EXE/SYS 类型、子系统、首选加载基址、入口点、SHA-256、PDB GUID/年龄与路径、时间戳、导入 DLL、导入/导出（含 forwarder）/本地符号、节区、字符串和 CLR/.NET 标记。
- PE 解析支持名称与序号导入、命名与 `Ordinal_N` 导出、`EXPORT` forwarder、COFF 函数符号，以及 x86-64 `.pdata` 异常表函数边界恢复。
- 按导出函数生成可折叠调用树；ELF 解析 ARM64/x86/x86-64/ARM32 的直接调用和 PLT/GOT 导入符号，PE x86/x86-64 解析直接调用、IAT 间接调用/跳转 thunk 与 `.pdata` 函数边界；调用者/被调用项可一键在树中定位并展开路径。
- 支持选中单个函数做 decode-only 反编译，绕过全量反编译遇到的不支持 SIMD 指令。
- ELF 安全检查包括 RELRO、NX、Stack Canary、FORTIFY、PIC/PIE、TEXTREL 等；PE 安全检查包括 ASLR、High Entropy VA（x64）、DEP/NX、CFG、Force Integrity、Stack Cookie、SafeSEH（x86）、Authenticode 存在性、W^X、重定位、COFF 符号和 CLR/.NET 提示。
- 使用内置 ILSpy / `ICSharpCode.Decompiler` 对 .NET/CLI DLL/EXE 生成 C# 代码并输出 `.cs` 文件，支持 AnyCPU、x86、x64 的 IL-only 程序集；自动检测目标框架并从目标目录解析依赖程序集。
- 使用 RetDec v5.0 对原生 ELF 和 PE 生成 C 伪代码，并保留 `.dsm`、`.ll`、`.bc` 和 `.config.json` 中间结果；PE 输入会保留 `.dll` / `.exe` / `.sys` / `.efi` 扩展名交给 RetDec。
- 在“C 伪代码 / C# 代码”页左侧显示可折叠代码结构树，按命名空间、类型、成员分层展示；支持搜索筛选、展开/折叠全部与点击定位到对应行，分隔条可拖动调整宽度。
- 支持含中文/空格的文件名和输出目录。
- 支持亮色/暗色主题切换，选择会自动保存。
- 首页保留最近成功分析的 ELF/PE/.NET/IFix 文件记录，可一键重新打开或清空。
- 应用内“帮助”提供 GitHub 项目主页、使用说明和检测更新入口。
- 检测更新读取 GitHub 最新正式发布版，覆盖已最新、发现新版、暂无正式版和网络失败反馈。
- 所有分析都在本机离线完成，不会执行目标 `.so` / `.dll` / `.exe`，也不会上传文件。

## 下载与运行

前往 [GitHub Releases](https://github.com/suboy1219/so-decompiler/releases/latest) 下载最新版：

```text
SO-Decompiler-v1.1.1-win-x64.zip
```

解压后双击 `SoDecompiler.exe` 即可运行。这是自包含的 Windows x64 程序，不需要另外安装 .NET、Java 或 RetDec。

从源码构建后的发行版路径：

```text
dist\SoDecompiler\SoDecompiler.exe
```

1. 双击 `SoDecompiler.exe`。
2. 拖入 `.so` / `.dll` / `.exe` 文件或 `.patch.bytes` 补丁，或点击“选择 .so / .dll / .exe / 补丁”。
3. 查看“概览”，确认架构和依赖；右上角可切换亮色/暗色主题，或打开“帮助”查看仓库并检测更新。
4. 在“调用树”页查看原生 ELF/PE 的函数关系；点击右侧调用者/被调用项的“定位”可跳回树中对应位置，选中函数后可点击“反编译选中函数”。
5. 点击“开始反编译”：原生 ELF/PE 生成 C 伪代码，.NET/CLI 程序集还原 C# 代码。
6. 在“C 伪代码”或“C# 代码”页查看结果：左侧“代码结构”树可搜索、展开/折叠，点击节点会定位到对应行；也可点击“打开输出目录”。

IFix 补丁不需要点击“开始反编译”：载入后会自动切到“IFix 补丁”页。

对于 `.NET/CLI` 程序集：点击“开始反编译”后会使用内置 .NET 反编译引擎直接生成 C# 代码，不需要配置 RetDec。`FairyGUI.dll` 这类 Unity Managed DLL 或普通 C# DLL 属于 IL-only 程序集，可直接还原；若程序集引用同目录下的 Unity/第三方 DLL，引擎会优先从目标文件所在目录解析这些依赖。混合模式程序集仅还原其中的托管 IL 部分。

默认输出目录：

```text
<剩余空间最多的固定分区>:\SO Decompiler\output\<文件名>_<时间戳>\
```

程序启动时会按固定分区的可用空间从大到小探测，优先选择剩余空间最多的可写分区（例如当前机器会选择 `E:\SO Decompiler\output\<文件名>_<时间戳>\`）；若固定分区均不可写，则依次回退到 `%USERPROFILE%\Documents\SO Decompiler\output\` 和 `%LOCALAPPDATA%\SoDecompiler\output\`。

同一目录下会包含（按文件类型生成）：

- `<文件名>.cs`：内置 .NET 反编译引擎生成的 C# 代码（.NET/CLI 程序集）。
- `<文件名>.c`：RetDec 生成的 C 伪代码（原生 ELF/PE）。
- `<文件名>.dsm`：反汇编文本。
- `<文件名>.ll` / `.bc`：LLVM IR / bitcode。
- `<文件名>.config.json`：RetDec 配置与分析信息。

## 帮助与更新

应用右上角“帮助”提供以下入口：

- GitHub 项目主页：`https://github.com/suboy1219/so-decompiler`
- 使用说明：项目 README
- 检测更新：读取 GitHub 最新正式发布版，并显示已最新、发现新版、暂无正式版或网络失败

## 支持范围

### ELF

ELF 元数据解析覆盖常见 32/64 位、大小端架构，包括 x86、x86-64、ARM32、ARM64、MIPS、PowerPC、RISC-V、LoongArch 等。

调用树覆盖：

- ARM64：`BL` / `B` 直接调用，PLT/GOT 解析。
- x86-64 / x86：`E8` / `E9` / `EB` 直接调用启发式，PLT/GOT 解析。
- ARM32：ARM 模式 `BL` / `B`；Thumb 代码暂不解析。

未命名、被剥离的本地函数无法作为调用树的根节点，指向它们的调用会计入“未解析调用目标”。

### PE（DLL / EXE / SYS）

PE 原生解析覆盖 PE32 与 PE32+，可展示 x86、x86-64、ARM64、ARM32、RISC-V 等常见 Machine 类型的元数据、节区、导入导出、字符串与安全属性。

PE 调用树当前支持 x86 与 x86-64：

- 解析导出函数、COFF 函数符号与 x86-64 `.pdata` 异常表函数边界。
- 解析 `E8` / `E9` / `EB` 直接调用启发式，以及 `FF 15` / `FF 25` 和裸 `FF 25` thunk 对应的 IAT 导入。
- 仅导出表无本地符号时仍可构建调用树；无导出函数时会退回展示可识别的本地函数。
- ARM64 等其他架构的 PE 仍可查看元数据、符号和字符串，但暂不生成自动调用图。

`.NET/CLI` 程序集（含 AnyCPU、x86、x64 和混合模式）：

- 原生解析会识别 CLR 元数据，并显示 `.NET IL` / `.NET 混合模式` 标记、架构后缀、OsAbi 与安全属性提示。
- 反编译由内置 ILSpy / `ICSharpCode.Decompiler` 引擎完成，直接输出 `.cs` 文件，不依赖 RetDec 或外部 dnSpy/ILSpy 工具。

### .NET / C#（DLL / EXE）

- 支持 AnyCPU、x86、x64 的 IL-only 托管程序集，包括普通 C# DLL/EXE 和 Unity Managed DLL（如 `FairyGUI.dll`）。
- 自动检测目标框架（.NET Framework / .NET Core / .NET Standard），并优先从目标文件所在目录解析依赖程序集；建议将依赖 DLL 与目标放在同一目录。
- 混合模式程序集仅还原其中的托管 C# 部分，原生机器码部分不在 .NET 反编译范围内。
- 混淆、裁剪或依赖缺失可能导致部分类型/成员显示不完整；失败时请查看“日志”页。

### RetDec 反编译范围

RetDec 实际生成 C 伪代码的能力以其支持范围为准：

- 32 位：x86、ARM、MIPS、PIC32、PowerPC。
- 64 位：x86-64、ARM64。

其他架构仍可查看 ELF/PE 元数据、符号、节区和字符串，但反编译后端可能拒绝生成 C。

### IFix 补丁

使用内置 `zh-en_6.6.6 / IFix 0.0.0.0` 指令表，支持 `IFIXPKG1` 补丁包。当前覆盖：

- 补丁版本、补丁块数量、程序集名和指令表版本。
- 热更方法映射、方法体、局部变量数、栈深、异常处理表。
- 方法体中的 IFix IL，以及调用、字段、字符串、分支等常见指令。
- 每个热更方法及附加方法体的启发式伪 C#。

伪 C# 是启发式结果，补丁本身不保存返回类型和 `static`/实例信息，因此统一以 `object` 展示，不能视为可编译源码。

## 注意事项

- 原生 ELF/PE 的“反编译”结果是启发式 C 伪代码，不是原始源码，通常不能直接编译；.NET 程序集由 IL 还原为 C#，可读性更高，但混淆、缺失依赖或编译器优化仍可能导致无法直接编译。
- 去除符号、高强度优化或加壳会明显降低可读性。
- PE 调用图通过扫描可执行节区识别调用指令，可能把代码中的立即数/数据误判为调用，产生少量伪边或“未解析目标”；该结果仅用于辅助浏览。
- `.NET` 反编译依赖程序集元数据和依赖解析；缺失依赖 DLL、混淆或混合模式的原生部分可能造成 C# 不完整。
- PE 的 Authenticode 属性只检查证书数据目录是否存在，不验证签名有效性；ASLR/CFG 等属性也只反映 PE 头部和加载配置声明。
- RetDec 全量反编译某些 ARM64 库时可能遇到不支持的 SIMD 指令。此时切到“调用树”，选中函数后使用“反编译选中函数”只处理该区间。
- 为控制发行包体积，内置 RetDec 关闭了静态代码签名检测，因此不会自动识别所有静态链接库函数。
- 发行包未进行代码签名。首次运行时 Windows SmartScreen 可能显示提醒。
- RetDec 是独立的 C++ 进程；解析恶意构造的二进制仍可能存在第三方解析器漏洞风险。建议以普通用户权限运行，并只处理可信来源或已获授权的文件。

## 项目结构

```text
so-decompiler/
  src/SoDecompiler/              WPF 桌面程序与 ELF/PE/.NET 解析/反编译器
  backend/retdec/                精简版 RetDec v5.0 运行时
  tests/samples/                 x86-64 / ARM64 回归样例
  scripts/build.ps1              发布构建脚本
  scripts/make_icon.py           生成应用图标
  dist/                          构建产物
```

## 从源码构建

要求：

- Windows 10/11 x64
- .NET 10 SDK

开发构建：

```powershell
dotnet build .\src\SoDecompiler\SoDecompiler.csproj -c Debug
```

发布构建并生成 ZIP：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

输出：

```text
dist\SoDecompiler\SoDecompiler.exe
dist\SO-Decompiler-v1.1.1-win-x64.zip
```

## 实现说明

- `BinaryAnalyzer` 读取文件头魔数，将 `MZ` 分发到 `PeAnalyzer`，将 `\x7fELF` 分发到 `ElfAnalyzer`，并统一执行 512 MB 文件大小限制。
- `ElfAnalyzer` 直接读取 ELF header、program header、section header、dynamic 表、动态符号表和 GNU/SysV hash 表，不依赖外部解析库。
- `PeAnalyzer` 直接解析 DOS/PE/COFF 头、可选头、节表、导入表、导出表、COFF 符号表、x86-64 `.pdata` 异常表、Debug Directory（CodeView `RSDS`/`NB10`）、CLR 目录与 Load Config，不使用 `dumpbin`/`Dependencies` 等外部工具。
- `DotNetDecompiler` 使用 `ICSharpCode.Decompiler.CSharp.CSharpDecompiler`（ILSpy 引擎）将 .NET/CLI 程序集整体反编译为 C#，通过 `TargetServices` 检测目标框架，并用 `UniversalAssemblyResolver` 从目标目录和可用运行库解析依赖。
- `AppPaths` 启动时按 `DriveInfo.AvailableFreeSpace` 降序选择剩余空间最多的固定分区，在 `<盘符>:\SO Decompiler\output` 下创建任务目录，并保留文档目录与 `%LOCALAPPDATA%\SoDecompiler\output` 回退。
- `CodeOutlineParser` 使用内置轻量扫描器解析 C# 与 C 伪代码，生成命名空间/类型/成员树节点；代码页支持搜索、展开/折叠与点击定位，超过 800 万字符的文件会跳过结构解析以保证载入速度。
- `IFixPatchAnalyzer` 直接解析 `IFIXPKG1` 字节流；`IFixDisassembler` 和 `IFixPseudoDecompiler` 基于内置指令表还原 IL 与伪 C#。
- IFix 指令表来自固定工具 `D:\CSG_CODE_Client\CSG_cn_cn\trunk\Project\IFixToolKit\IFix.exe`：profile `zh-en_6.6.6 / IFix 0.0.0.0`、magic `0x40AFFA0D4E67E8E5`、181 个操作码。应用只内置提取出的元数据，不运行、不修改也不分发该工具。
- `CallGraphAnalyzer` 对 ELF 基于函数符号、`.plt` 和 `.rela.plt` 构建直接调用图；PLT 目标若对应已定义函数会回指本地函数，只有真正外部符号才作为导入叶子。
- `CallGraphAnalyzer` 对 PE 建立 IAT 槽到导入符号的映射，识别跳转 thunk 后扫描直接调用和 IAT 调用；x86-64 使用导出符号、COFF 符号与 `.pdata` 边界组织函数，边界外或无法命中的目标计入未解析调用。
- C++ 符号使用内置的轻量 Itanium 反修饰器显示，原始 mangled 名保留在节点提示中。
- RetDec 通过独立进程调用，标准输出与错误流实时回传界面；暂存输入按扩展名命名为 `input.dll` / `input.exe` / `input.sys` / `input.efi` 或 `input.so`，便于后端正确识别格式。
- RetDec 对非 ASCII 输出路径存在兼容问题，因此程序会先在纯 ASCII 临时目录中处理，再把全部结果复制回用户选择的中文/Unicode 目录。
- 前台只读取生成结果，不会加载或执行分析目标。

## 测试

仓库内附带同一份 C 源码编译出的 x86-64 和 ARM64 ELF 样例。已验证：

- ELF 架构、依赖、节区、导入/导出符号识别。
- 无节表 ELF 的符号恢复。
- ARM64/x86-64 样例的调用树构建与 PLT 导入解析。
- 中文输入/输出路径。
- x86-64 与 ARM64 的真实 C 伪代码生成。
- PE32（x86）与 PE32+（x86-64）的导入/导出、forwarder、PDB、节区、安全属性与 IAT 调用树解析。
- x86-64 `.pdata` 函数边界恢复，以及导出函数/本地函数的调用边解析。
- `.NET/CLI` AnyCPU IL-only 程序集（如 Unity Managed DLL）的托管识别与完整 C# 反编译，并验证自包含单文件发行版输出一致。
- 使用内置 RetDec 对 PE32+ DLL 执行全量反编译与单函数 decode-only 反编译。
- 代码结构树对复杂 C# 与 C 伪代码的结构解析、搜索筛选与行定位，以及默认输出分区按剩余空间自动选择。

详见 `tests/README.md`。

## 更新日志

### v1.1.1

- 修复主界面版本徽标固定显示 `v1.0` 的问题，现自动读取应用版本。
- 主界面副标题与 README 补齐 `.NET` 反编译能力说明。
- 完善 README 的下载入口、发行包说明与更新日志。

### v1.1.0

- 新增 PE（DLL / EXE / SYS）解析与 IAT 调用树。
- 新增 .NET/CLI 程序集识别与 C# 反编译。
- 新增代码结构树与按剩余空间自动选择输出目录。

## 第三方组件

- RetDec v5.0，MIT License。
- Tencent InjectFix（仅指令表元数据参考），MIT License。
- OpenSSL 1.1.1w 运行库，OpenSSL/SSLeay License。
- AvalonEdit 6.3.1.120，MIT License。
- ICSharpCode.Decompiler 11.3.0.10298（ILSpy 反编译引擎），MIT License。
- .NET 10 Runtime，MIT License。

完整许可见 `THIRD-PARTY-NOTICES.md` 及 `backend/retdec/` 下的许可证文件。
