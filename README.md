# Zoom 英中字幕

Windows 桌面悬浮字幕。实时显示英文，按句翻译成简体中文。支持 Zoom、其他桌面应用、系统播放设备和麦克风。程序独立运行，无需会议机器人或主持人安装插件。

![系统声音模式下的桌面字幕窗口](docs/window.png)

## 在 Windows 上运行

使用 64 位 Windows 11、64 位 Python 3.12（含 pip）和 .NET Framework 4.8。构建使用系统的 C# 编译器及 Windows PowerShell。生成试播音频需要 Windows 英语语音包。

在仓库根目录打开 PowerShell，执行

```powershell
py -3.12 build.py
& ".\dist\Zoom 英中字幕.exe"
```

如果没有 Python 启动器，可以使用 Python 3.12 的完整路径运行 `build.py`。初次构建需要联网获取 Python 依赖和语音、翻译模型。模型按 SHA-256 校验后放入应用目录。依赖单独安装到 `dist\ZoomCaption\lib`，运行时使用构建所用的 Python 解释器。保留程序和旁边的 `ZoomCaption` 文件夹。

## 使用

1. 先点「试播」检查界面和英中翻译。试播只处理本机生成的示例语音。
2. 用左下角的音源菜单选择目标程序、麦克风、二者混合，或播放设备。单独捕获应用时请使用桌面程序。系统声音模式会接收同一设备上所有应用的播放声音。
3. 点「开始字幕」，出现「等待声音」后开始发言。按 Esc 停止。最小化窗口不会停止收音。
4. 底部模型菜单控制识别和翻译模式。Aa 可调整字号、浅色或深色主题，以及保留 3 或 4 组字幕。长句自动换行。

停止字幕后，点击顶栏齿轮或按 `Ctrl+,` 打开设置。可选择监控软件、设置 API 密钥和 HTTP 代理，或开启本地翻译历史。监控软件默认是 Zoom.exe，按进程名匹配，可能包含多个同名进程及子进程。选中浏览器会涉及其他标签页的声音。会议软件内静音不会关闭独立的麦克风输入。

| 模式 | 英语识别 | 中文翻译 | 发给 OpenAI 的数据 |
| --- | --- | --- | --- |
| 完全离线 | 本机 | 本机 | 无 |
| 本机识别 + GPT 翻译 | 本机 | 所选 GPT 模型 | 英文文本 |
| OpenAI 识别 + GPT 翻译 | gpt-live-transcribe | 所选 GPT 模型 | 检测到的语音及短暂前后缓冲、英文文本 |

没有配置密钥时默认使用完全离线模式。在线功能需要用户自己的 OpenAI 项目密钥、所选模型的访问权限和 API 额度。可选 GPT-6.3 Astra 或 GPT-6.2 Sol。在线试播也会产生 API 用量。语音识别没有预置术语表。翻译可以参考当前会话前两句英文，可在模型菜单关闭。

## 数据与隐私

- 使用前请确认会议和组织允许收音、在线处理及保存文字。多人重叠、背景音乐、长停顿和口音都会影响识别。语音或翻译服务不可用时，程序会提示相应的本机回退状态。
- 设置保存在当前 Windows 用户的 `%LOCALAPPDATA%\ZoomCaptionLocal`。密钥由 Windows DPAPI 加密。代理可选，支持无需认证的 HTTP CONNECT 代理。开启后两个在线环节都通过该代理连接，代理失败不会自动切换成直连。
- 新安装默认关闭历史。开启后，每次会话独立保存为本地明文 TXT，包含时间戳和英中对照。程序不保存会议录音，也不会将历史文件用作下次会话的上下文。按 `Ctrl+H` 打开历史文件夹，可在停止字幕后手动删除文件。
- `Ctrl+M` 切换精简模式，`End` 回到最新字幕。共享桌面时请留意字幕窗口是否可见。

## 构建与测试

```powershell
py -3.12 -I -S -B tests\test_config.py
py -3.12 -I -S -B tests\test_offline.py
```

第二项需要先完成构建，使用本机生成的试播语音，检查字幕对应关系与应用进程筛选。已有模型缓存和依赖 wheel 文件时，可以给构建脚本传入 `--cache`、`--wheels` 和 `--output`。

## 组件

- WPF 界面与 Windows 进程音频捕获，Python 处理实时识别、分句和翻译。
- 本机识别和标点使用 [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 的 NeMo Streaming FastConformer 与 [Edge-Punct-Casing](https://github.com/frankyoujian/Edge-Punct-Casing) 模型。人声检测使用 [Silero VAD](https://github.com/snakers4/silero-vad)。
- 离线翻译使用 [Argos Translate](https://github.com/argosopentech/argospm-index) 英中模型、SentencePiece 和 CTranslate2。原始 OPUS-MT 模型由 Jörg Tiedemann 和 Santhosh Thottingal 发布，遵循 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。模型与依赖各自遵循上游许可。
- 在线识别接入 [OpenAI Realtime Transcription](https://developers.openai.com/api/docs/guides/realtime-transcription)。
