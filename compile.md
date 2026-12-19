# Guía de compilación y pruebas (PeakStickers)

Comandos rápidos para compilar, probar en el juego y publicar en Thunderstore.

---

## Compilar y probar en el juego

Con `<DeployModFiles>true</DeployModFiles>` en `Config.Build.user.props`, compilar copia automáticamente `ema28pro.PeakStickers.dll` a:
- Steam: `C:\Program Files (x86)\Steam\steamapps\common\PEAK\BepInEx\plugins\`
- Thunderstore Mod Manager (perfil `Default`): `%APPDATA%\Thunderstore Mod Manager\DataFolder\PEAK\profiles\Default\BepInEx\plugins\`

### Compilar en Debug (rápido para probar cambios)
```powershell
dotnet build
```

### Compilar en Release + generar `.zip` de Thunderstore
```powershell
dotnet build -c Release
```
- DLL compilado: `artifacts\bin\PeakStickers\release\ema28pro.PeakStickers.dll`
- Paquete `.zip` de Thunderstore: `artifacts\thunderstore\release\CoolShitREN-PeakStickers-<version>.zip`

### Compilar sin copiar al juego
```powershell
dotnet build -c Release -p:DeployModFiles=false
```

### Limpiar y recompilar desde cero
```powershell
dotnet clean
dotnet build -c Release
```

---

## Publicar nueva versión en Thunderstore

1. Sube el número de `<Version>` en `src/PeakStickers/PeakStickers.csproj` (ej. `0.1.0` -> `0.1.1`).
2. Actualiza `CHANGELOG.md` con los cambios de esa versión.
3. Genera el paquete y súbelo:

### Opción A — Subida automática (requiere token configurado en CredentialManager)
```powershell
dotnet build -c Release -p:PublishTS=true -v d
```

### Opción B — Subida manual
```powershell
dotnet build -c Release
```
Y sube el `.zip` generado en `artifacts\thunderstore\release\` desde la web de Thunderstore.

---

## Logs y configuración del mod (para depurar)

- **Log de BepInEx (Steam):**
  `C:\Program Files (x86)\Steam\steamapps\common\PEAK\BepInEx\LogOutput.log`
- **Log de BepInEx (Thunderstore Mod Manager):**
  `%APPDATA%\Thunderstore Mod Manager\DataFolder\PEAK\profiles\Default\BepInEx\LogOutput.log`
- **Archivo de configuración del mod:**
  `BepInEx\config\ema28pro.PeakStickers.cfg`
- **Carpeta donde se guardan los stickers generados:**
  `Mis Imágenes\PEAK Stickers\<fecha>\`

### Ver los logs del mod en PowerShell
```powershell
Select-String -Path "$env:APPDATA\Thunderstore Mod Manager\DataFolder\PEAK\profiles\Default\BepInEx\LogOutput.log" -Pattern "PeakStickers|Sticker"
```
