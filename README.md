# WherePath

Gerenciador de armazenamento para Windows que mostra o que ocupa espaço, permite explorar pastas em uma interface interativa e revela a origem dos downloads quando disponível.

## Alfa 0.1.0

Na primeira abertura, selecione os discos que o app pode ler. Use **Teia** ou **Colunas** para visitar pastas, o caminho superior para voltar e a lista lateral para selecionar arquivos. A origem aparece quando o arquivo conserva o metadado local do Windows.

Em Configurações, escolha o tema, ajuste as cores e o movimento e altere as unidades permitidas. As preferências ficam no perfil local do Windows.

A varredura usa tamanho lógico, ignora pontos de nova análise e pode indicar tamanho parcial. O gráfico mostra um subconjunto dos maiores itens quando o nível tem muitas pastas. A lista lateral mostra todos os itens encontrados.

## Compilar e verificar

Use Windows x64 e o SDK .NET 10.

```powershell
dotnet build
pwsh -File scripts/Verify.ps1
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/alpha
pwsh -File scripts/Verify.ps1 -Portable (Resolve-Path artifacts/alpha/WherePath.exe)
```
