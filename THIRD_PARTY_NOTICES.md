# 译层 LingoLayer · 第三方组件与许可

2026-12-30 核对，适用于 Windows x64 自包含便携版。以下路径均相对于 `LingoLayer.exe` 所在目录。随包许可和版权声明请与对应文件一同保留。

## 运行时与本地存储

- [.NET 与 Windows Desktop Runtime](https://dotnet.microsoft.com/) 10.0.16（MIT），包含 WPF。System.Numerics.Tensors 9.0.0（MIT）。
- Microsoft.Windows.SDK.NET.Ref 10.0.19041.57 提供 `Microsoft.Windows.SDK.NET.dll` 和 `WinRT.Runtime.dll`，包许可见 [Windows SDK 许可条款](https://aka.ms/WinSDKLicenseURL)。

- Microsoft.Data.Sqlite.Core 10.0.9，MIT，https://github.com/dotnet/efcore
- SQLitePCLRaw.bundle_winsqlite3、core 和 provider.winsqlite3 2.1.11，Apache-2.0，https://github.com/ericsink/SQLitePCL.raw 。使用 Windows 自带的 winsqlite3，不随应用分发系统 DLL。

## 图像处理和推理引擎

- [OpenCvSharp4](https://github.com/shimat/opencvsharp) / runtime.win 4.11.0.20250507（Apache-2.0）。原生包另含 OpenCV FFmpeg 视频封装 `opencv_videoio_ffmpeg4110_64.dll`。
- Sdcb.PaddleOCR 3.3.2、Models.Local 3.3.1、Models.LocalV5 3.0.0、Models.Shared 2.7.0.1、Sdcb.PaddleInference 3.3.1、runtime.win64.mkl 3.3.1.70（包声明为 Apache-2.0）。YamlDotNet 18.1.2（MIT）。
- PaddleInference 的原生依赖包括根目录的 ONNX Runtime 1.11 系列、Paddle2ONNX、oneDNN 3.6.2、MKLML。各原生组件及视频封装的许可需分别核对。
- GPU 推理使用 Microsoft.ML.OnnxRuntime.DirectML / Managed 1.24.4（MIT），许可和第三方声明见 `gpu/`。Microsoft.AI.DirectML 1.15.4 的二进制适用 Microsoft 专有许可，见 `gpu/dml/LICENSE.txt`。另附 `LICENSE-CODE.txt` 和 `ThirdPartyNotices.txt`。
- [PaddleSharp](https://github.com/sdcb/PaddleSharp) 提供 [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) 模型与本机推理绑定。使用 Windows 字体，不另行复制系统字体。参考 [LunaTranslator 的 OCR 调度思路](https://github.com/HIllya51/LunaTranslator/blob/main/src/LunaTranslator/textio/textsource/ocrtext.py)，没有合入其源码。

## OCR 模型与字典

- PaddleOCR 包内模型包括 CPU 回退使用的 ChineseV5 文字检测和识别模型（PP-OCRv5，Apache-2.0）。
- 文件版 [PP-OCRv5 mobile](https://github.com/PaddlePaddle/PaddleOCR) 识别模型（Apache-2.0）：[官方模型目录](https://paddle-model-ecology.bj.bcebos.com/paddlex/official_inference_model/paddle3.0.0/) 下的 {arabic,latin,th,korean,cyrillic,devanagari}_PP-OCRv5_mobile_rec_infer.tar 中的 inference 文件。
- 游戏对白识别：[PP-OCRv6 Medium ONNX](https://huggingface.co/PaddlePaddle/PP-OCRv6_medium_rec_onnx/tree/50c7eacafc52fa7bcf4194e8cd08e46f8558504b)（PaddlePaddle，Apache-2.0），模型 SHA-256 9c09abf0957f7968c7586464b7397b84ad2387a0497a351af40e9acc71b673ba。
- 另含 PaddlePaddle 官方 ONNX 权重及对应字典（Apache-2.0）：[PP-OCRv6 Small 复核](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_rec_onnx/tree/b8f84f0b80c529de40b4fbb3544b84fa7233a513)、[PP-OCRv6 Medium 检测](https://huggingface.co/PaddlePaddle/PP-OCRv6_medium_det_onnx/tree/61323801669c338b7891481ec7bac61ce31b576a)、[PP-OCRv5 阿拉伯文](https://huggingface.co/PaddlePaddle/arabic_PP-OCRv5_mobile_rec_onnx/tree/14aaedcd75825982689ecf5cd64ab33ee083215a)、[PP-OCRv5 泰语](https://huggingface.co/PaddlePaddle/th_PP-OCRv5_mobile_rec_onnx/tree/1d4adbbafb1034a2fd6618498575b81ea7b69f69)。
- 日语横排：[rtr46/meiki.txt.recognition.v0](https://huggingface.co/rtr46/meiki.txt.recognition.v0/tree/a28cf5874dc2438ebb1c86336be26bcec51e3375)（LGPL-3.0）。原始 ONNX 权重 meiki.text.rec.v0.960x32.onnx 未改动，仅更名为 models/meiki/inference.onnx，可单独替换；SHA-256 3e96bc772fbee9717e536a6353032bb944c3382dd2f6960ef4890decda43b000。许可文本见 models/meiki/。未捆绑 Python 程序。
- 韩语识别：[Beeam9/korean-ppocrv6-small-rec](https://huggingface.co/Beeam9/korean-ppocrv6-small-rec/tree/d47e7e9279e7e403b66f61106b2b828e17255b43)（Apache-2.0）。原 model.onnx 改名为 inference.onnx，SHA-256 22727987388a77f450b1cef20bea435f427d3aca63ed5b52c9fe2687b077e941；随附原字典 inference.yml。
- 越南语、缅甸语使用 Tesseract LSTM。越南语模型：[tessdata_fast/vie.traineddata](https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/main/vie.traineddata)（Apache-2.0）。缅甸语模型、原生 x64 组件及来源见便携包 Burmese/SOURCES.txt 和 Burmese/licenses。

## 使用范围

此版本为个人本地试用包。对外分发前应另行核对模型、原生组件和其他依赖的授权并保留相应许可及版权声明。
