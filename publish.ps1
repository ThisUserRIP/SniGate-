dotnet publish src/AiSniProxy.App -c Release -r win-x64 --self-contained true -o publish `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true