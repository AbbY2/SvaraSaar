# Third-party notices

## PA — AI voice notes assistant

SvaraSaar is a clean C# rewrite. Its pipeline design, matching algorithms and tuned default values
(VAD limits, conversation gaps, speaker thresholds, similarity thresholds, transcript junk filter)
are based on PA by Ayush Tomar: https://github.com/ayushtomarpsl-commits/pa-voice-notes

```
MIT License

Copyright (c) 2026 Ayush Tomar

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
```

## Models (none are bundled; each is downloaded on first use)

- Speech to text: OpenAI Whisper weights in whisper.cpp GGML form, MIT License,
  https://huggingface.co/ggerganov/whisper.cpp.
- Voice activity: Silero VAD v6.2.3, MIT License, https://github.com/snakers4/silero-vad.
- Speaker voices: 3D-Speaker CAM++ (speech_campplus_sv_zh_en_16k-common_advanced), Apache License 2.0,
  https://github.com/modelscope/3D-Speaker, as packaged by sherpa-onnx.

- Meaning search: sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2, Apache License 2.0,
  https://huggingface.co/sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2 (downloaded on first use,
  pinned to commit e8f8c211226b894fcb81acc59f3b34ba3efd5f42; its SentencePiece word pieces come from XLM-RoBERTa, MIT).
- Microsoft.ML.Tokenizers (NuGet), MIT License, © .NET Foundation and Contributors.
- Minutes of meeting as Word files: DocumentFormat.OpenXml 3.3.0 (NuGet), MIT License, © Microsoft Corporation,
  https://github.com/dotnet/Open-XML-SDK.
- Built-in notes: Microsoft.AI.Foundry.Local 2.3.1 and Microsoft.AI.Foundry.Local.Runtime (NuGet), MIT License,
  © Microsoft Corporation, https://github.com/microsoft/Foundry-Local; it brings ONNX Runtime GenAI (MIT) and
  Betalgo.Ranul.OpenAI (MIT). The models are downloaded from the Foundry Local catalog on first use, each under its
  own licence: Qwen 3.5 2B / 4B / 9B (Apache License 2.0, © Alibaba Cloud, https://huggingface.co/Qwen).

## SoundFlow and SoundFlow.Extensions.WebRtc.Apm (built-in echo cancellation)

https://github.com/LSXPrime/SoundFlow (version 1.4.2)

```
MIT License

Copyright (c) 2025 LSXPrime

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the “Software”), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED “AS IS”, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## WebRTC Audio Processing Module (inside SoundFlow.Extensions.WebRtc.Apm)

As listed in SoundFlow's own third-party notices:

```
4. WebRTC Audio Processing Module (APM)
License: BSD-3-Clause
Copyright (c) 2011, The WebRTC project authors. All rights reserved.

The SoundFlow WebRTC extension utilizes a standalone version of the WebRTC APM, 
maintained by the PulseAudio project.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

  * Redistributions of source code must retain the above copyright
    notice, this list of conditions and the following disclaimer.

  * Redistributions in binary form must reproduce the above copyright
    notice, this list of conditions and the following disclaimer in the
    documentation and/or other materials provided with the distribution.

  * Neither the name of Google nor the names of its contributors may
    be used to endorse or promote products derived from this software
    without specific prior written permission.

```

## NuGet packages in the build

Each package keeps its own license file in the NuGet cache and in its repository.

| Package | License |
| --- | --- |
| Microsoft.WindowsAppSDK (runtime included in the app) | Microsoft Software License Terms (redistributable) |
| H.NotifyIcon.WinUI | MIT |
| NAudio.Core, NAudio.Wasapi | MIT |
| Microsoft.ML.OnnxRuntime | MIT |
| Whisper.net, Whisper.net.Runtime, Whisper.net.Runtime.Vulkan | MIT |
| org.k2fsa.sherpa.onnx | Apache-2.0 |
| Microsoft.Extensions.AI.OpenAI, Microsoft.Extensions.Hosting | MIT |
| System.CommandLine, Microsoft.Win32.SystemEvents, System.Security.Cryptography.ProtectedData | MIT |
| Microsoft.Data.Sqlite.Core | MIT |
| SQLitePCLRaw.bundle_e_sqlite3mc (SQLite3 Multiple Ciphers) | Apache-2.0 (SQLite itself is public domain; SQLite3MC is MIT) |
| ModelContextProtocol | Apache-2.0 |
| xunit.v3 (tests only, not shipped) | Apache-2.0 |
