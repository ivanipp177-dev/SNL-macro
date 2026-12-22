# nView-macro

nView-macro — программа для работы с цифровой камерой, установленной на стереомикроскопе или макроустановке. Приложение поддерживает захват изображений и видео, измерения и расширенную глубину резкости (EDF).

## Требования

- Windows 10/11 x64
- .NET SDK 10
- ToupCamSDK (не входит в репозиторий)

SDK можно указать при сборке параметром `ToupCamSdkDir`:

```powershell
dotnet build -p:ToupCamSdkDir=D:\MicroscopeSoft\MicroLab\ToupCamSDK
```

## Сборка, тесты и запуск

```powershell
dotnet test tests/MicroLab.Tests
dotnet test tests/MicroLab.Imaging.Tests
dotnet test tests/MicroLab.Calibration.Tests
dotnet run --project src/MicroLab.App -- --sim
```

Данные и настройки nView-macro хранятся отдельно от MicroLab, в `%LocalAppData%\SNL-macro`. Имя папки данных сохранено для совместимости.
