# Ajuda do RavenCommander

O RavenCommander é um gerenciador de arquivos de dois painéis que combina as formas de trabalho do Total Commander e do Midnight Commander.
Cada ação tem uma tecla; a paleta de comandos **Alt+X** (F9 no perfil MC) encontra qualquer comando pelo nome. A faixa de opções
no topo reúne os comandos por tema (Início, Exibir, Ferramentas, Arquivos compactados, Rede; as configurações e a ajuda ficam em **Arquivo**);
a seta na sua extremidade direita a recolhe, deixando só as abas. O que não está nela (movimento do cursor,
histórico…) tem sua tecla e está na paleta. F9 mostra as teclas de atalho da faixa de opções (perfil TC).

## Painel

| Tecla | Ação |
| --- | --- |
| Tab | alternar painel |
| Enter | entrar, abrir (arquivos compactados também) |
| Backspace | diretório pai |
| Insert / Space | marcar (Space: também o tamanho do diretório) |
| Num+ / Num− / Num* | marcar por máscara, desmarcar, inverter |
| Ctrl+F3…F7 | ordenar por nome, extensão, data, tamanho, sem ordenação |
| Ctrl+H | arquivos ocultos |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | visualização resumida, completa, em miniaturas |
| Ctrl+B | visão em árvore plana: os arquivos dos subdiretórios em uma única lista (de novo: volta) |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | visualização rápida, informações, árvore de diretórios no outro painel |
| Ctrl+T / Ctrl+W | nova aba, fechar aba |
| Alt+F1 / Alt+F2 | volume no painel esquerdo / direito |
| Ctrl+D | diretórios favoritos |
| Ctrl+Alt+L | navegação vinculada (o outro painel acompanha) |

## Operações com arquivos

| Tecla | Ação |
| --- | --- |
| F3 / F4 | visualizador / editor |
| F5 / F6 | copiar / mover (também com máscara de destino: `*.bak`; vários destinos com `;`: `/mnt/a; ~/b`) |
| Shift+F6 / F2 | renomear |
| F7 | novo diretório |
| F8 / Shift+F8 | para a lixeira / excluir permanentemente |
| Ctrl+M | renomeação múltipla (F2 modelos, F3 lista de nomes no editor externo) |
| Alt+Enter | propriedades (permissões, proprietário, chattr) |
| Alt+F5 / Alt+F9 | compactar / descompactar |
| Ctrl+Shift+F3 | edição hex |
| Ctrl+Shift+U | ferramentas (dividir, somas de verificação, codificação em partes, impressão…) |

## Pesquisa

A janela de pesquisa **Alt+F7** pesquisa por nome, conteúdo (texto, palavra inteira, expressão regular, bytes hex), tamanho e
data; o botão “Enviar ao painel” mostra as ocorrências como um painel em que todas as operações com arquivos atuam sobre os arquivos reais.
Também encontra duplicados. **Shift+F2** compara os diretórios dos dois painéis, **Ctrl+Shift+D** compara dois arquivos.

## Visualizador

Esc fecha · Space/PageDown avança a página · H hex · W quebra de linha · E codificação · F7 / F3 pesquisa · Ctrl+G vai para uma linha, um deslocamento `0x…`
ou uma porcentagem · N / P próximo / anterior arquivo · Ctrl+B / Alt+B marcadores · F acompanhar (tail) · T visualização do código-fonte ou
formatada de Markdown e HTML. Arquivos de texto `.gz`, `.bz2`, `.xz` e `.zst` são exibidos descompactados.

## Editor

Ctrl+S salvar (a codificação e o fim de linha são mantidos) · Ctrl+F / Ctrl+H localizar e substituir · Ctrl+G linha ·
Ctrl+F2 / F2 marcador · Ctrl+B parêntese correspondente · Ctrl+Space completar · Ctrl+] ctags · Ctrl+Shift+R / Ctrl+Shift+P
macro · Ctrl+Shift+X filtro · Alt+Q parágrafo · Insert sobrescrever · Ctrl+E codificação e fim de linha · Alt+arrastar ou
Alt+Shift+setas: seleção em coluna (retangular); digitar, excluir, copiar e colar atuam em cada linha dela ·
Ctrl+Z / Ctrl+Y desfazer, refazer.

## Linha de comando e terminal

A linha de comando abaixo dos painéis é executada no shell do terminal integrado; **Ctrl+O** mostra ou oculta o
terminal. O `cd` integrado também funciona em arquivos compactados e locais remotos. Macros: `%f` o arquivo sob o cursor, `%F` o do
outro painel, `%d` / `%D` diretórios, `%s` / `%S` itens marcados, `%t` / `%T` apenas os marcados. Tab completa,
Up/Down percorrem o histórico, Ctrl+Enter insere o nome do arquivo sob o cursor, Ctrl+Shift+Enter o seu caminho. O painel
acompanha o diretório do shell (bash, zsh, fish).

## Rede e arquivos compactados

**Ctrl+F**: conexões (SFTP, FTP, FTPS, GVfs), conexões ativas, log. **Ctrl+Shift+Y**: sincronizar. Enter abre
arquivos compactados; ZIP e a família tar também podem ser modificados.

## Configurações

**Ctrl+Alt+K** teclas (perfil TC / MC, teclas próprias, conflitos, restauração de fábrica). **Arquivo → Configurações → Idioma**: English,
Magyar, Deutsch, Français, Español, Português, 简体中文, 日本語, ou o idioma do sistema; entra em vigor após
reiniciar. **Arquivo → Editar faixa de opções**: a faixa de opções pode ser alterada (abas, grupos, botões e seu tamanho). As
configurações ficam em `~/.config/RavenCommander`; o comando “Configurações” as exporta e importa. Ctrl+Plus / Ctrl+Minus /
Ctrl+0: zoom.
