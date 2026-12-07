# WebVisor

Gerenciador de armazenamento para Windows que mostra o que ocupa espaço, permite explorar pastas em uma interface interativa e revela a origem dos downloads quando disponível.

## WebVisor 1.0.0

[Baixar o executável portátil para Windows x64](https://github.com/abereppo/WebVisor/releases/latest). Abra o arquivo `WebVisor-1.0.0-win-x64.exe` para usar o aplicativo sem instalação.

O Gráfico anima a subida das barras ao abrir a visualização ou trocar de pasta e fica alinhado com o painel de conteúdo. Os menus contextuais têm divisórias mais discretas e os rótulos ficam mais perto da borda esquerda. A interface usa Cascadia Code e respeita a preferência de movimento reduzido.

Na primeira abertura, o WebVisor pede permissão para ler o disco do Windows. Se você recusar, o aplicativo fecha. Ao aceitar, a leitura começa e a janela mostra as pastas visitadas e os itens ignorados. Com os totais prontos, o explorador aparece na mesma janela. A primeira abertura usa o tema do Windows no pop-in e no carregamento. Nas seguintes, a abertura usa o tema salvo no WebVisor e só lê o disco se ele continuar autorizado. Se a raiz falhar, a tela oferece **Tentar novamente** e **Sair**. Quando a leitura é parcial, passe o cursor sobre a localização atual para consultar o aviso.

Os totais das pastas ficam em memória durante a sessão. Ao navegar sem filtros pelo disco já lido, o WebVisor lista apenas o nível atual e recupera os totais dos descendentes. **Atualizar leitura** descarta os totais guardados. Fechar a janela de abertura interrompe a leitura. Autorize outros discos e fontes em **Configurações → Permissões**.

A verificação usa uma fonte sintética e cobre o carregamento, os totais na abertura, o clique na Teia, a reutilização de totais com variação de maiúsculas e minúsculas no caminho, a leitura parcial, nova tentativa e cancelamento.

O explorador traz a árvore de pastas à esquerda e um seletor de **Teia**, **Gráfico** de colunas e **Apenas árvore**. A troca mantém o diretório em foco e as pastas expandidas. Use o botão na borda da árvore para recolhê-la ou o botão no topo para reabri-la. As setas de cima percorrem o histórico. A busca e o menu da localização atual ajudam a saltar entre pastas. O menu de três pontos reúne métricas, relatórios, filtros e o **Mapa de armazenamento**.

Os controles acima da árvore permitem selecionar um disco, abrir uma pasta por endereço como raiz, ordenar por tamanho, nome ou modificação e recolher as subpastas. As setas do rodapé alternam entre discos autorizados. Na Teia, a guia ao lado da árvore lista as subpastas imediatas do diretório em foco. Escolher um marcador seleciona a pasta e rola a árvore até ela. A localização na Teia fica em foco. A Teia abre com a área central livre. Abra o painel de detalhes pelo menu de três pontos ou pela seleção de um arquivo na árvore para ver o tamanho e a origem disponível nos metadados locais.

Na Teia, escolha uma pasta para levá-la ao centro ou arraste um nó para mover as conexões ao redor dele. Ao soltar, os nós se acomodam de volta. Passar o cursor sobre uma pasta amplia o nó e destaca seu vínculo na cor do tema. **Repor posições** volta à raiz do disco inicial e restaura o arranjo dos nós. Nas opções da visualização, o tamanho muda durante o ajuste do slider. As cores informativas indicam espaço livre no caso de discos e, nas pastas, a participação no tamanho lógico da pasta em foco. As pastas ficam amarelas a partir de 15% e vermelhas a partir de 35%. A preferência de movimento reduzido aplica as mudanças imediatamente.

A engrenagem abre **Configurações** sobre o explorador. **Aparência**, **Acessibilidade** e **Permissões** ficam à esquerda. O botão de fechar, Escape ou um clique no fundo retornam ao mesmo ponto da navegação. A moldura, os botões, os menus, os sliders e as barras de rolagem internas acompanham o tema ativo. Os ícones vetoriais mantêm a forma ao redimensionar a interface.

As animações do explorador usam transformações de renderização e opacidade. Painel lateral, zoom, arrasto e guia usam molas que preservam a velocidade ao mudar de direção. A abertura das pastas usa uma curva Bézier para coordenar a chegada ao centro com a entrada das subpastas. A guia desloca a rolagem nativa para manter a seleção e a virtualização da árvore. **Reduzir movimento** aplica as mudanças de forma imediata.

## Histórico da alfa 0.2.0

Execute o portátil para Windows x64 e escolha as fontes que o WebVisor pode ler. O explorador oferece Teia, Colunas, Árvore e Mapa. A lista lateral mostra arquivos e os detalhes do item selecionado. URLs de origem e referência são lidas localmente de `Zone.Identifier`, quando disponíveis.

- **Varredura:** o primeiro nível aparece antes dos totais. Os valores chegam em lotes e o cancelamento preserva o que já apareceu. A varredura usa metadados de diretório do Windows e guarda totais na sessão para evitar varrer os mesmos descendentes de novo. Use **Atualizar** para recarregar alterações no disco.
- **Aparência:** cinco temas, seletor visual de matiz, saturação e brilho, cor atual e prévia. Hexadecimal é opcional. Configurações também inclui escala de texto, movimento e permissões.
- **Análise:** árvore expansível, treemap com opções de apresentação, tamanho lógico, espaço alocado quando disponível, contagem, porcentagem, unidade e precisão. Há filtros de nome ou caminho, curinga, regex e regras de inclusão e exclusão. Em um filtro, separe regras por linha e comece com `!` para excluir. Os detalhes podem mostrar alocação, datas e proprietário.
- **Relatórios e ações:** exportação em PDF, impressão, ações de arquivos, compressão e descompressão NTFS. O menu **Mais** oferece integração opcional com o Explorador e reabertura elevada pelo Windows. Para destinos existentes, a cópia ou movimentação de pastas exige outro destino em vez de mesclar.
- **Fontes:** unidades locais, USB, pasta sincronizada e rede pelos caminhos do Windows. WebDAV e MTP têm integração de leitura. Credenciais WebDAV ficam em memória na sessão e só podem ser informadas para HTTPS. Quando a fonte não fornece alocação, a coluna mostra um traço.

### Correções e refatoração

| Problema | Correção |
| --- | --- |
| A 0.1.0 ocultava o nível até terminar de medir toda a subárvore. | Separação da listagem inicial, cálculo de totais e cache de sessão, com propagação de cancelamento e rejeição de lotes antigos. |
| A personalização dependia de entrada hexadecimal. | O gradiente visual tem matiz e navegação por teclado, com prévia e ações de aplicar ou cancelar. |
| A linha selecionada e os seletores nativos ficavam ilegíveis em tema escuro. | Seleção com contraste calculado e controle de seleção desenhado com as cores do tema. |
| A integração inicial do PDFsharp 6.5.0 falhou em tempo de execução por licença. | PDFsharp-WPF 6.2.4 com licença MIT incluída e teste que reabre o PDF gerado. |
| A revisão encontrou risco de mescla de pasta com destino redirecionado, acesso residual do mapa e indentação ambígua no PDF recursivo. | O destino de pasta deve estar livre, as leituras do mapa são canceladas ao perder a autorização e o relatório visita cada pasta antes dos descendentes. |
| Leitura do proprietário podia bloquear a UI e a atualização dos detalhes podia perder a posição da lista. | Consulta de proprietários em segundo plano com concorrência limitada e restauração da rolagem do painel. |

O código da interface foi dividido por configuração, visualização e ações. A enumeração, os adaptadores remotos e o relatório têm módulos próprios. Os controles e cartões seguem a direção visual do Figma, com diferenças de composição nas prévias de temas e no painel de detalhes.

### Desempenho

Em **30.720 arquivos e 504 pastas sintéticas**, nove rodadas alternadas com o cache do Windows aquecido e os mesmos bytes lógicos:

| Métrica | 0.1.0 | 0.2.0 |
| --- | ---: | ---: |
| Tempo até o motor publicar o primeiro nível | 37,16 ms, no término | 0,33 ms |
| Varredura completa, sem cache da aplicação | 37,16 ms | 35,57 ms |
| Revisita com cache válido | Reenumera a árvore | 0,36 ms |
| Alocação gerenciada na varredura completa | 13,88 MB | 2,15 MB |

Essas são medianas medidas no motor, sem renderização. A alocação acumulada da thread de teste é uma métrica diferente de RAM residente. Disco inteiro, cache frio, HDD e rede real exigem medições próprias.

### Cobertura e limites

Os testes exercitaram escopo de leitura, pontos de nova análise, caminho longo, tamanhos, alocação NTFS, cache e cancelamento, filtros, origem visível no painel, troca de visualização, árvore, treemap, escolha visual de cores, preferências, compressão NTFS, PDF multipágina e WebDAV em servidor HTTP de teste local.

A paridade com TreeSize Free é parcial. O WebVisor usa enumeração nativa por diretório, sem leitura direta da MFT. A versão não traz a prévia ao passar o mouse nem todas as opções do editor de filtros e do treemap da referência. MTP físico, compartilhamento SMB real, WebDAV autenticado, integração no menu do Explorador, impressão física e identificação WOF em arquivos reais ainda precisam de validação. MTP e WebDAV estão limitados à leitura; o aplicativo não abre arquivos MTP. O cache descreve o último retrato lido nesta sessão. Use **Atualizar** se os dados mudarem.

### Compilar e verificar

Use Windows x64, volume de teste NTFS e SDK .NET 10. O teste de WebDAV usa apenas a interface de loopback.

```powershell
dotnet build
pwsh -File scripts/Verify.ps1
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/alpha
pwsh -File scripts/Verify.ps1 -Portable (Resolve-Path artifacts/alpha/WebVisor.exe)
```

O PDFsharp-WPF é distribuído sob a [licença MIT](licenses/PDFsharp.txt), também disponível no menu **Mais → Licenças**.
A prévia tipográfica incorpora [Cascadia Code](https://github.com/microsoft/cascadia-code), distribuída sob a [SIL Open Font License 1.1](licenses/CascadiaCode.txt). A fonte também consta no menu **Mais → Licenças**.

