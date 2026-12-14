# Third-party credits

## Item images

The optional full-resolution item-image download and the 44 packaged Collector icons come from [RatScannerData release 20261117](https://github.com/RatScanner/RatScannerData/releases/tag/20261117). The bundle obtains game-derived icons from [tarkov.dev](https://tarkov.dev). The icons belong to Battlestate Games and their respective owners. The archive builder's MIT license covers the builder code. The archive includes additional third-party notices. StashScanner uses the item PNGs by their canonical IDs.

Archive SHA-256 `ff777706d4d563b4edb06ea1dfd222f10bd83633e333b71c4a652c56c3fc180c`.

Some bundled ammunition image references use game-derived icons from the [historical RatEye image collection](https://github.com/RatScanner/RatEye/tree/98f562f38b4a9c9d330ef700971d6adf5183595d/RatEyeTest/Data). The per-image citation and source hash are recorded in `verified-fixture-references.json`. Those credits also concern images.

## Recognition libraries

OpenCvSharp 4.9.0.20240103 and OpenCV 4.9.0 use the Apache License 2.0. Their license texts are included in this directory. The OpenCV video/FFmpeg component is omitted from the packaged build. SkiaSharp's MIT license and third-party notices are included alongside them.

The Tesseract .NET wrapper, native engine, and official English models use the Apache License 2.0. The model license is included in the tessdata directory. The standard model matches the [official tessdata_fast 4.1.0 English model](https://github.com/tesseract-ocr/tessdata_fast/blob/4.1.0/eng.traineddata), SHA-256 `7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2`. The source and checksum of the best English model are in `tessdata/market/provenance.json`.
