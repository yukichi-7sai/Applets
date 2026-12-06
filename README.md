# AppDock Applets

- [frame](frame/)
- [palette](palette/)
- [speak](speak/)
- [watch](watch/)

## ビルド

Windows x64、.NET 10 SDK、ビルド済みの[AppDock](https://github.com/yukichi-7sai/AppDock)のソースを用意します。AppDockの固定Nodeで次を実行します。出力先には新しいフォルダーを指定します。

```powershell
$appDock = (Resolve-Path ../AppDock).Path
$version = (Get-Content (Join-Path $appDock toolchain.json) -Raw | ConvertFrom-Json).node
$node = Join-Path $appDock ".tools/node/$version/node.exe"
& $node ./build.cjs speak $appDock ../packages/speak
```

出力は個別配布用の update.json と update.zip です。
