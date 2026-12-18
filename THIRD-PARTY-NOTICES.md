# Third-Party Notices

本发行版包含以下第三方组件。各组件的许可证适用于其自身代码和运行库。

## RetDec v5.0

- Project: https://github.com/avast/retdec
- Version: 5.0 (2022-12-08)
- License: MIT
- RetDec 许可全文：`backend/retdec/LICENSE-RetDec.txt` 与 `backend/retdec/share/retdec/LICENSE`
- RetDec 依赖许可：`backend/retdec/share/retdec/LICENSE-PELIB`、`backend/retdec/share/retdec/LICENSE-THIRD-PARTY`

内置的是 RetDec 官方 Windows 发行包的精简运行时，仅保留反编译所需的可执行文件、配置、Linux/ARM 类型信息和加密模式签名。静态链接代码签名库未包含；应用调用时使用 `--disable-static-code-detection`。

## OpenSSL 1.1.1w

- Project: https://www.openssl.org/
- Version: 1.1.1w
- License: OpenSSL License + SSLeay License
- 许可全文：`backend/retdec/LICENSE-OpenSSL.txt`

`libcrypto-1_1-x64.dll` 用于满足 RetDec Windows 可执行文件的运行库依赖。

## AvalonEdit 6.3.1.120

- Project: https://github.com/icsharpcode/AvalonEdit
- License: MIT
- Copyright: 2000-2025 AlphaSierraPapa for the SharpDevelop Team

## ICSharpCode.Decompiler 11.3.0.10298

- Project: https://github.com/icsharpcode/ILSpy
- Version: 11.3.0.10298
- License: MIT
- Copyright: 2011-2026 AlphaSierraPapa
- 使用方式：作为内置 ILSpy 反编译引擎，将 .NET/CLI 程序集还原为 C# 源码。
- 依赖组件：System.Collections.Immutable 9.0.0 与 System.Reflection.Metadata 9.0.0（MIT License，.NET Foundation and Contributors）。

## Tencent InjectFix

- Project: https://github.com/Tencent/InjectFix
- License: MIT
- 使用方式：仅参考固定工具 `D:\CSG_CODE_Client\CSG_cn_cn\trunk\Project\IFixToolKit\IFix.exe` 中的 `IFix.Core.Code` 指令表元数据，生成本项目的 `zh-en_6.6.6 / IFix 0.0.0.0` 操作码 profile。
- 本项目不包含、不运行、不修改也不分发 InjectFix 或 `IFix.exe` 的代码与二进制文件。

## .NET 10 Runtime

- Project: https://github.com/dotnet/runtime
- License: MIT
- Copyright: .NET Foundation and Contributors

## MIT License

The MIT License (MIT)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
