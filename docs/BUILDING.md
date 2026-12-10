# 构建 Mason

## 构建环境

- Windows 10 / 11。
- .NET Framework 4.8，以及可用的 .NET Framework C# 编译器 `csc.exe`。
- Windows PowerShell 5.1。
- Python 3.10+，仅使用标准库。
- Visual Studio 2022 Build Tools 的 C++ 工具链和 Windows 10 SDK，用于编译候选窗的原生标红组件及菜单桥接。

源码仓库带有公共词库、上游 0.17.4 引擎安装器、云输入二进制及 x86 / x64 菜单与文字绘制组件。Mason 的托管程序和文字绘制组件从源码构建，安装包不包含开发源码、编译脚本或独立托盘入口。

## 构建运行安装包

在仓库根目录执行：

```powershell
python -B .\_files\scripts\build_release.py --output-dir .\release\Mason
```

该命令依次编译 x86 / x64 原生标红组件、语音听写与手机听写接收程序、WPF 设置程序、图形安装器和运行库，再按清单生成运行目录 `release/Mason`。输出目录必须不存在；如果已经构建过，选择一个新的目录名，保留旧结果。

生成的 `release/Mason/Mason.Install.exe` 是安装入口。发布时将整个 `Mason` 文件夹压缩，不能仅分发这个 EXE。包内 `_files/install-manifest.json` 记录每个运行文件的大小和 SHA-256。

如果托管程序和原生组件已经编译好，可以传入 `--no-build` 仅生成运行目录。

64 位 Windows 离线听写可以选装普通话模型。将 [Zipformer 普通话 INT8 模型](https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-streaming-zipformer-zh-int8-2025-06-30.tar.bz2) 的三个 ONNX 文件和 `tokens.txt`，与 [sherpa-onnx 2.0.4 CPU 运行库](https://github.com/k2-fsa/sherpa-onnx/releases/download/v2.0.4/sherpa-onnx-v2.0.4-win-x64-shared-MT-Release-no-tts-lib.tar.bz2) 的三个运行 DLL 及许可文件放入同一个目录。用 `--voice-model-dir` 指向该目录即可打进安装包。标准安装包采用按需下载。下载后的离线包保存在个人数据的 `voice-model` 目录，并在后续升级时复用。内置包仍可从设置程序同目录的 `voice-model` 加载。

## 单文件安装器

已有完整安装 ZIP 时，可用 `tools/setup/build_setup.ps1` 生成单文件离线安装器。它是直接启动的 Windows 窗体程序，ZIP 和版本校验信息都嵌入 EXE，显示校验与解包进度后再打开原有图形安装向导；不经过 IExpress 或隐藏的 PowerShell 启动壳。每次构建使用新的构建目录和输出文件名，保留构建材料供复核。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\setup\build_setup.ps1 `
  -PackageZip .\Mason-2.5.0-Windows.zip `
  -OutputExe .\Mason-2.5.0-Setup.exe `
  -BuildDir .\build\setup-2.5.0
```

## 简拼与学习回归

已有 Mason 安装时，可使用安装中的 Rime DLL 运行隔离测试；`--program` 指向包含 `rime.dll` 的程序目录：

```powershell
python -B .\_files\scripts\tests\verify_learning.py --program "D:\Program Files (x86)\Mason\程序" --output .\build\learning-check
python -B -m unittest discover -s .\_files\scripts\tests -p test_correction_settings.py
```

输出目录必须不存在。回归使用新建的私有词库，覆盖合法简拼、真实错拼标红、两次主动选词置顶、柔性排序、分页、取消和重启后的记录保留，不写入个人选词记录。

## 原生标红组件

`build_release.py` 会自动调用以下编译步骤，也可以单独执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\_files\scripts\build_native_text.ps1 -PackageDir . -BuildDir .\build\native-text
```

Lua 纠错扩展保留原始拼音，并标记疑似误按的字母位置；原生组件在候选窗中把这些字母绘制为红色。安装器为 Mason 的 x86 / x64 客户端连接对应组件，保留客户端代码与菜单入口。绘制组件使用系统的 DirectWrite / Direct2D 对象，只调整自身对象的方法表，系统 DLL 保持原样。

## 重新编译原生菜单桥接

在已经具备 C++ 编译环境的机器上，先执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\_files\scripts\build_native_menu.ps1 -PackageDir . -BuildDir .\build\native
```

然后重新生成运行包。菜单桥接源码位于 `_files/native`，现成 x86 / x64 DLL 与源码一起提供。

## 源码结构

| 路径 | 内容 |
| --- | --- |
| `_files/ui` | WPF 设置与安装界面、运行库、程序入口、图标、项目版本和 GitHub 地址 |
| `_files/scripts` | 配置后端、模糊音、纠错开关、词库更新、运行时脚本和构建脚本 |
| `_files/native` | Windows 原生菜单桥接、候选窗文字绘制与 x86 / x64 DLL |
| `_files/rime` | 白霜拼音方案、公共词库、模型、转换和 Lua 扩展 |
| `_files/cloud` | 云候选脚本与依赖 |
| `docs/screenshots` | 当前设置界面截图 |

`project-info.json` 的 `github_url` 指向本仓库。“检查更新”请求 `https://api.github.com/repos/DENGGL2/mason-ime/releases/latest`，比较正式 Release 的 `v主版本.次版本.修订版本` 标签。

匿名 API 额度耗尽时，后端读取同一仓库 `/releases/latest` 的官方稳定版跳转地址作为备用检查，不需要访问令牌。

未发布到 Release 的源码修改不会被版本检查识别。发布新版时，应同时更新项目版本、程序版本信息和运行清单，并发布相应正式标签及安装包。

含中文的 PowerShell 脚本使用带 BOM 的 UTF-8 编码，以兼容 Windows PowerShell 5.1。上游组件的原始许可与来源说明保留于相应目录及 `THIRD_PARTY_NOTICES.md`。
