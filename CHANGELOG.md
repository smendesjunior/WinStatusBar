# Registro de mudanças do WinStatusBar

As mudanças relevantes de cada versão entregue. O formato segue o [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e as versões seguem o [versionamento semântico](https://semver.org/lang/pt-BR/):
- **PATCH** para correções;
- **MINOR** para novidades compatíveis;
- **MAJOR** para mudanças incompatíveis.

A compilação (data e hora UTC) é o que o atualizador compara. A versão é para as pessoas.

## [2.17.0] - 2027-01-01 · compilação 20270101190253

### Adicionado

- Em Rede, o histórico opcional registra até 100 períodos de conexão nas últimas 24 horas. Fica desligado por padrão, guarda os dados neste PC sem nomes ou endereços de rede e permite exportar ou apagar os registros.
- Em Sobre e suporte, o comprovante da última instalação mostra as etapas confirmadas, as pendências e a situação atual do WebView2.

### Corrigido

- A barra confere a origem dos processos do Qira antes de encerrá-los, respeita o cancelamento e distingue uma saída pendente. As ações em arquivos informam o que foi concluído mesmo quando parte da seleção desaparece ou a verificação final falha.
- O painel de energia separa atualizações da tela de ações do usuário. As configurações recuperam durações inválidas sem perder outras preferências e retomam a cópia no OneDrive após uma falha temporária, preservando alterações de outro computador.
- Rede identifica o conjunto de adaptadores e as lacunas de medição. Os testes manual e automático respeitam a mesma fila e o upload contabiliza apenas blocos confirmados. Reabrir o painel Wi-Fi mantém a tentativa em andamento.
- A barra respeita o prazo de nova consulta do Claude e confere a origem das leituras do Gemini e dos créditos Microsoft. Os painéis de CPU, GPU, aplicativos, bateria e área de transferência indicam leituras incompletas.
- Ajustes na bandeja, nos atalhos, no contraste, na escala, nos gráficos de uso e na busca das configurações. O instalador verifica o WebView2 antes da troca de arquivos e a remoção confere as etapas antes de informar sucesso.

### Alterado

- Atualizamos o Windows App SDK para 2.7.2, o Win2D para 1.4.0 e o SDK do WebView2 para 1.0.4443.33.

## [2.16.3] - 2026-12-31 · compilação 20261231122903

### Corrigido

- O executor verifica o arquivo que foi autorizado e protege o destino durante uma substituição. O Word preserva a seleção ao inserir conteúdo e a barra recusa o fechamento de documentos com alterações pendentes.
- O chat separa respostas de conversas diferentes, avisa quando uma resposta chega incompleta e preserva cópias em conflito no histórico. Arquivos de mídia são verificados antes de abrir.
- O envio de chaves de API respeita o serviço e o endereço configurados. A retomada do Codex confere a sessão e a autorização antes de iniciar uma execução paga.
- A barra reaproveita as janelas dos monitores que permaneceram conectados. A coleta de rede diferencia uma leitura parcial, falta de resposta e ausência de tráfego.
- Ajustes no histórico da área de transferência, nos atalhos, na identificação de processos, nos indicadores de uso e no tratamento de falhas de atualização.
- O brilho externo do arco-íris acompanha o contorno e se ajusta a fundos escuros, como os do Word e do Edge. Ele permanece visível durante a animação e se apaga antes de atingir as abas ou o título da janela.

## [2.16.1] - 2026-12-30 · compilação 20261231022258

### Corrigido

- O brilho do arco-íris acompanha todo o contorno da pílula e continua sobre a barra de título ao trocar de janela. A barra desenha o brilho em uma única camada para evitar a emenda sobre o título e reforça o contorno em fundos próximos do preto, como o das abas do Edge.

## [2.16.0] - 2026-12-29 · compilação 20261230024153

### Adicionado
- O acompanhamento lê o task.md da conversa do Antigravity e as listas de tarefas nas respostas das IAs do chat e das ações da barra.

### Corrigido
- O painel e o indicador acompanham as atualizações do plano do Codex mesmo durante a dedução de etapas. O plano pode chegar a 100% antes do fim da resposta.

## [2.15.0] - 2026-12-29 · compilação 20261229130841

### Novidades

- Os gráficos de CPU, memória, GPU e rede deslizam da direita para a esquerda entre as leituras. Os números e os intervalos de coleta continuam iguais. Na rede, as linhas de envio e recebimento se movem juntas.
- A rolagem acompanha a taxa de atualização de cada tela a partir de 59 Hz. Em PCs com até quatro processadores lógicos ou até 8 GB de memória disponível para o aplicativo, a meta é de 30 quadros por segundo. A mesma meta vale para telas de frequência mais baixa ou desconhecida.

## [2.14.0] - 2026-12-28 · compilação 20261229025519

### Novidades

- Cada monitor controla as animações da sua barra, do chat e dos painéis. Em 60 Hz, os efeitos contínuos desenham a 30 quadros por segundo. Acima de 60 Hz, acompanham a atualização da própria tela, mesmo quando outra tela do PC é mais lenta.
- O brilho arco-íris, os ícones das IAs, os indicadores de carregamento e o velocímetro mantêm a velocidade dos movimentos ao mudar de monitor. Janelas ocultas e módulos recolhidos deixam de pedir quadros.

## [2.13.2] - 2026-12-28 · compilação 20261229022051

### Correções

- O chat mostra a etapa atual e a conferência dos resultados no cartão de andamento. Os planos de execução e os comprovantes intermediários deixam de ocupar a resposta.
- O executor devolve os resultados à IA sem repetir a pergunta de conclusão a cada lote bem-sucedido. As orientações de recuperação continuam nos casos de erro ou de alteração pendente.

## [2.13.1] - 2026-12-23 · compilação 20261223165710

### Correções

- O chat do Codex consulta o catálogo de plugins quando o pedido inclui uma menção `@nome`. A sintaxe do PowerShell e os resultados automáticos do executor não disparam essa consulta.

## [2.13.0] - 2026-12-22 · compilação 20261223012848

### Novidades

- As configurações agora têm uma barra lateral fixa, abas por assunto e busca com Ctrl+F. Permissões e plugins ganharam uma página própria, e as contas podem ser consultadas por serviço.
- O seletor de IA reúne as opções de chat, API, aplicativos e sites de cada empresa, com as mesmas animações do menu Ações. O robô com visor colorido identifica o modo “Escolha por mim”.

### Correções

- Os cantos do campo de mensagem e da janela do chat agora são concêntricos, inclusive quando há avisos.

## [2.12.3] - 2026-12-22 · compilação 20261223004520

### Correções

- No chat, dois cliques selecionam a palavra e três selecionam o texto inteiro da mensagem ou do campo de digitação.
- A janela acompanha o ponteiro desde o primeiro movimento ao arrastar o cabeçalho.
- O executor encerra a renomeação quando o Windows confirma todos os itens selecionados. Se um chat web ficar um minuto sem responder após uma ação confirmada, a barra mostra o resultado e avisa que pode haver etapas pendentes.

## [2.12.2] - 2026-12-22 · compilação 20261223001651

### Correções

- Contexto, Web e Editar mantêm a cor de Ações enquanto estão ligados, inclusive ao reabrir o chat ou mudar o tema.

## [2.12.1] - 2026-12-22 · compilação 20261223000512

### Correções

- O DeepSeek Chat agora pode abrir a janela de autenticação durante o login e receber o resultado na página original. O chat em segundo plano continua bloqueando pop-ups.

## [2.12.0] - 2026-12-22 · compilação 20261222225949

### Novidades

- DeepSeek Chat usa a conta do site oficial num perfil separado do acesso por API. O painel envia o contexto, recebe respostas e devolve à conversa o resultado das ferramentas do Windows. A leitura de imagens usa o texto reconhecido pelo Windows.
- Web agora pode pesquisar no Bing com a IA local, Copilot, Qira, Gemini, API e Antigravity. A busca é opcional por destino e conversa. Apenas a pergunta digitada vai ao buscador. A resposta com os resultados da pesquisa usa modo de leitura.

### Correções

- O chat permanece aberto durante o envio e a resposta quando outra janela recebe o foco. Contexto, Web e Editar usam a cor de Ações quando ligados.
- O Explorador identifica os itens selecionados na aba visível, mostra a quantidade no painel e confere a seleção antes da execução. A pasta destacada na árvore lateral deixa de ser tratada como arquivo selecionado.
- Renomear preserva a pasta de origem e não substitui destinos existentes. Pedidos diretos para retirar um texto dos nomes de fotos e arquivos usam os nomes reais, preservam extensões e informam conflitos.

## [2.11.1] - 2026-12-22 · compilação 20261222223013

### Correções

- No modo Editar, Copilot e Qira recebem também o texto reconhecido localmente pelo Windows na primeira imagem, para ajudar quando o chat não exibe a captura. O Copilot verifica se o campo de envio aceita arquivos.
- O Qira mantém as fontes nas respostas de leitura sem acrescentá-las ao bloco de execução do Windows.

## [2.11.0] - 2026-12-22 · compilação 20261222222410

### Novidades

- O terminal devolve a saída, os erros e o código de saída à IA antes da resposta final. Com uma pasta confirmada, o comando começa nela, salvo indicação de outro diretório.
- A ferramenta de tela lista os monitores e permite ler a imagem de um deles ou da área de trabalho inteira sob demanda. Ações explícitas do Gemini e Copilot não são mais descartadas como chamadas de bastidores.
- Todas as IAs integradas ao painel, inclusive o Qira, usam o contexto confirmado da janela, da pasta e da seleção. Pedidos diretos de organização por extensão, controle da janela e ajuste de volume podem ser executados e conferidos pelo Windows sem esperar o modelo.
- Os atalhos de chat externo oferecem Ações locais para trocar para a IA local antes do envio.

### Correções

- Gemini pela conta Google e Copilot recebem instruções mais curtas. A barra preserva o lote inteiro e evita executar um exemplo de JSON como se fosse uma ordem.
- O painel volta a um modelo disponível se o modelo local escolhido for removido.

## [2.10.1] - 2026-12-22 · compilação 20261222214437

### Correções

- No Ollama, o pedido digitado aparece depois dos dados de contexto e dos anexos para ajudar o modelo a identificar o que deve executar.
- Quando o usuário pede para recolher uma janela à barra de tarefas, a IA local pode corrigir uma tentativa de encaixe lateral antes de mover a janela.

## [2.10.0] - 2026-12-22 · compilação 20261222213740

### Adicionado

- Com edição e controle do computador ativos, modelos compatíveis do Ollama agora podem chamar ferramentas do Windows diretamente na conversa. A IA local recebe os resultados de cada etapa para decidir como continuar.
- A barra identifica a janela de origem mesmo depois que o chat ganha foco. No Explorador, informa à IA os nomes reais de até 40 itens selecionados, incluindo extensões ocultas.

### Correções

- O executor confere se a janela foi minimizada, maximizada, restaurada ou fechada e recusa a ação se o identificador passou para outro processo.
- Pedidos de alteração no Windows podem continuar após uma consulta. A barra evita repetir operações já concluídas e mostra o resultado confirmado se o modelo ficar sem resposta depois de agir.

## [2.9.4] - 2026-12-22 · compilação 20261222205535

### Correções

- A IA local reconhece mais formas de pedir a organização por extensão, como “coloque os arquivos dessa pasta de acordo com extensão dos arquivos”. Selecionar arquivos e subpastas juntos no Explorador mantém a referência à pasta aberta. A organização só move os arquivos soltos.
- Quando o pedido exige alterar arquivos, a IA local pode continuar depois de consultar uma janela ou listar uma pasta. Se a alteração falhar, a barra preserva o motivo da falha e evita anunciar a consulta como conclusão do pedido.

## [2.9.3] - 2026-12-22 · compilação 20261222184653

### Correções

- Com a edição e o controle do computador ativos, a IA local organiza por extensão os arquivos da pasta anexada ou aberta no Explorador. A barra confere a aba e os arquivos movidos, preserva as subpastas e avisa se já houver um arquivo com o mesmo nome no destino.
- O executor pede à IA local que corrija planos enviados como JSON comum e recusa comandos que poderiam mover uma pasta inteira ao tentar filtrar arquivos.
- Ao criar, listar, copiar, mover ou renomear arquivos, a IA local mantém o caminho da pasta escolhida mesmo quando o Windows redireciona Documentos para o OneDrive. A barra interrompe tentativas idênticas após uma falha e mostra o motivo.
- A lhama do Ollama volta a aparecer e a se movimentar na barra e no menu enquanto o modelo trabalha, inclusive com vários monitores.

## [2.9.2] - 2026-12-17 · compilação 20261217223348

### Correções

- O acompanhamento de tarefas mantém na memória as etapas das 20 conversas acompanhadas por último. Antes, depois da 20ª conversa desde a abertura da barra, as conversas novas se substituíam e a barra recarregava as etapas a cada troca.
- O histórico de cópias mantém os ícones dos 96 aplicativos usados por último. Antes, depois do 96º aplicativo, os novos se substituíam e os ícones eram lidos de novo.

## [2.9.1] - 2026-12-17 · compilação 20261217215750

### Correções

- O acompanhamento de tarefas guarda a posição de leitura das 20 conversas lidas por último. Antes, depois da 20ª conversa desde a abertura da barra, as conversas novas se substituíam e a barra relia o arquivo inteiro a cada troca.
- Encontrar duplicados continua quando um arquivo está aberto em outro programa, sem permissão de leitura ou foi apagado durante a busca. O resultado informa quantos arquivos ficaram fora da comparação.
- Nas conversões de áudio e vídeo, se a saída temporária não puder ser apagada, a barra mostra o erro da conversão ou o cancelamento, e não o erro da limpeza.

## [2.9.0] - 2026-12-17 · compilação 20261217141317

### Novidades

- A linha do Gemini mostra as tarefas que o GemLatch Switch entrega ao Gemini, como os pedidos do Antigravity: o projeto, o passo atual (tarefa recebida, lendo arquivos, pesquisando no código) e quando o Gemini espera a sua permissão. O Antigravity continua com as tarefas dele. Durante a delegação, a barra acompanha o Gemini, que é quem está trabalhando.

### Alterações

- As cotas do Gemini atualizam no mesmo intervalo do Codex e do Antigravity: a cada minuto no modo Tempo real, em vez de a cada 5 minutos. A barra também relê a cota quando uma tarefa do GemLatch termina.

### Correções

- O intervalo escolhido para as cotas vale para o Gemini desde a abertura da barra. Antes, um intervalo maior que 5 minutos só valia depois de salvar as configurações de novo.

## [2.8.4] - 2026-12-16 · compilação 20261216134650

### Correções

- As cotas do Antigravity usam o glifo monocromático que acompanha o tema da barra. A pílula de atividade mantém o cone colorido animado.
- A primeira cota ganha mais espaço quando aparece logo após a pílula. A distância entre as demais cotas permanece igual.

## [2.8.3] - 2026-12-16 · compilação 20261216133835

### Correções
- A barra identifica as cotas de 5 horas e de 7 dias do Antigravity com o nome e o ícone do serviço. Os detalhes continuam mostrando quais modelos compartilham cada limite. As dicas do menu de agentes acompanham os valores de cota exibidos.
- A pílula e o menu usam a animação de cada IA em atividade. O pico do Antigravity sobe com a base fixa, o anel luminoso do Grok gira ao redor do centro escuro e três pontos orbitam o núcleo do Qira. O brilho do Copilot converge para o centro, a estrela do Gemini gira em quartos de volta e a baleia do DeepSeek nada.
- A animação do Ollama aparece só quando ele é o servidor local ativo.

## [2.8.2] - 2026-12-16 · compilação 20261216131320

### Correções

- Os limites do Antigravity seguem o intervalo escolhido em Cotas e tarefas. No modo Tempo real, a barra consulta o agy a cada minuto. A contagem regressiva acompanha o relógio e a barra consulta o saldo quando um limite se renova.
- Com várias IAs em execução, o modo Automático reconhece o Antigravity em primeiro plano. A pílula anima o ícone do aplicativo durante a tarefa. Ao fixar a Qira, a barra também mostra as respostas do chat híbrido.
- O menu de agentes volta a animar as IAs em atividade. Pedidos de IA pelo menu Ações agora aparecem na pílula como os pedidos do chat.

## [2.8.1] - 2026-12-16 · compilação 20261216122808

### Correções

- O menu Ações volta a abrir diretamente nas categorias PDF, Word, Excel, PowerPoint e demais grupos. As categorias relevantes para a seleção aparecem primeiro. A busca agrupa os resultados e o botão de voltar retorna à categoria ou à busca anterior.

## [2.8.0] - 2026-12-16 · compilação 20261216120906

### Novidades

- O menu Ações sugere tarefas para arquivos, textos, slides, células e objetos selecionados. Escolha diretamente na lista, busque por tarefa ou aplicativo e crie ações com suas próprias instruções.
- Junte PDFs, converta imagens, reconheça texto, organize cópias de arquivos e corte vídeos localmente. As ações com IA respeitam o seletor do chat, inclusive a opção Escolha por mim.
- Edite diretamente em campos compatíveis, Word, Excel, PowerPoint e AutoCAD. As edições nativas conferem novamente o destino. No Excel, as mudanças ficam em uma cópia da aba. Algumas funções dependem do executor e das ferramentas instaladas.

### Alterações

- O atalho configurado abre a conversa no centro da área útil. Um clique na barra abre a janela no alto. O painel ganhou mais espaço entre os controles, cantos arredondados, sombra reforçada, acrílico, destaque do Windows e transições que respeitam as preferências de movimento do sistema.
- A conversa usa balões distintos para cada lado. A identificação da IA, o tempo e o botão de copiar ficam no rodapé da resposta.

## [2.7.4] - 2026-12-15 · compilação 20261215201858

### Correções

- Ao alternar entre monitores com escalas diferentes, o painel da área de transferência volta a preencher a moldura, com os cartões no tamanho correto e todos os controles visíveis.
- As miniaturas mostram a imagem inteira na proporção original. Ao copiar um arquivo de imagem, o nome aparece abaixo da prévia sem cobri-la.

## [2.7.3] - 2026-12-15 · compilação 20261215122209

### Correções

- O compositor do Windows anima os cartões e as categorias enquanto a moldura de acrílico e a sombra ficam no lugar. A barra evita reposicionar duas janelas a cada quadro. Ao inverter o movimento, a animação continua da posição atual.

## [2.7.2] - 2026-12-15 · compilação 20261215121140

### Correções

- Ao voltar de uma categoria ou reabrir o painel, a lista podia saltar para o meio ou o fim do histórico. A lista agora começa no primeiro cartão e respeita a rolagem iniciada logo após a troca.
- A barra reaproveita os botões das categorias ao trocar de aba quando todos cabem na tela.

## [2.7.1] - 2026-12-15 · compilação 20261215120238

### Correções

- A área de transferência reaproveita os cartões ao reabrir e prepara a sombra antes do atalho. A entrada e a saída evitam cálculos forçados de layout durante a animação.
- Um índice local em disco permite consultar o histórico sem manter todos os textos e a formatação na memória. As prévias, as miniaturas e a pesquisa carregam em segundo plano. Os originais continuam nos mesmos arquivos.
- Fixados ocupa a segunda posição. As demais categorias seguem em ordem alfabética.

## [2.7.0] - 2026-12-15 · compilação 20261215114227

### Novidades

- Use o lápis ou F2 para nomear qualquer cartão, fixado ou não. Você pode pesquisar pelo nome, editar ou apagar o título. O conteúdo colado continua igual.
- Em Área de transferência, ative os nomes automáticos para novas cópias neste PC. O seletor do Escolha por mim usa um modelo leve. O provedor pode receber o aplicativo de origem e um trecho filtrado de até 160 caracteres, domínio, nome de arquivo ou dimensões da imagem. O filtro pode deixar passar dados privados. A opção vem desligada. Para itens antigos, peça uma sugestão no próprio cartão.

### Correções

- A barra flutuante ganhou cantos suavizados e uma sombra mais ampla e discreta. A entrada e a saída acompanham os quadros da tela e movem a janela e a sombra juntas.

## [2.6.0] - 2026-12-15 · compilação 20261215110451

### Alterações

- A barra da área de transferência agora flutua acima da barra de tarefas, com fundo acrílico, cantos mais arredondados e sombra externa mais visível.
- Os itens fixados aparecem somente em **Fixados**. Ao desafixar, eles voltam ao histórico geral e à categoria correspondente.
- A barra de filtros permanece estável quando você troca de aplicativo. Para localizar cópias de um aplicativo, digite o nome dele na busca.

### Correções

- A rolagem mantém a posição ao girar a roda rapidamente ou receber novas cópias. O foco de um cartão fora da tela não puxa mais a lista de volta para o início.

## [2.5.0] - 2026-12-15 · compilação 20261215033725

### Novidades

- O Win+V e o botão da área de transferência abrem uma barra na parte inferior do monitor. Arraste a alça para ajustar a altura e use a roda do mouse ou as setas para percorrer os cartões. O histórico, os itens fixados e os atalhos de emojis são mantidos.
- A barra desliza ao abrir e fechar. Os cartões se deslocam para receber novas cópias. Passe o mouse sobre um cartão para copiar, fixar ou excluir e pressione Espaço para ver a prévia. As animações respeitam a preferência do Windows.
- A barra continua aberta enquanto você copia em outros aplicativos. O alfinete permite voltar a fechar ao clicar fora. Use os filtros de tipo ou de aplicativo e digite para pesquisar.

## [2.4.2] - 2026-12-14 · compilação 20261215024622

### Correções

- Quando a conta só tem limite semanal, a barra centraliza o texto de 7 dias e a porcentagem ao lado do ícone do Codex ou do Claude, inclusive com a fonte reduzida.

## [2.4.1] - 2026-12-14 · compilação 20261215012659

### Correções

- A barra volta a atualizar as cotas do Claude quando o acesso temporário vence e a sessão ainda é válida. Se a verificação da conta não renovar o acesso, a barra inicia o Claude Code em modo seguro, sem enviar mensagem ao modelo.
- A barra, os menus e os avisos identificam o limite semanal do Codex mesmo quando ele vem em primeiro lugar. Quando a conta do Codex ou do Claude informa apenas o limite semanal, a barra mostra uma única linha de 7 dias.

## [2.4.0] - 2026-12-14 · compilação 20261214222542

### Novidades

- O menu de cotas do Codex mostra o saldo da API assim que o painel de faturamento da OpenAI responde, mesmo quando os gráficos demoram ou estão indisponíveis. Basta entrar uma vez com uma conta que tenha acesso ao faturamento. A barra reutiliza a sessão enquanto ela for válida.

### Correções

- A pílula da IA tem a mesma altura do campo de pesquisa. O brilho se dissipa suavemente sobre a barra de título da janela abaixo, sem interferir nos cliques.
- Os painéis flutuantes reservam espaço para a barra de rolagem. No painel de rede, os botões, gráficos e listas acompanham a largura dos detalhes do adaptador. Os demais painéis também respeitam o espaço disponível na tela.

## [2.3.14] - 2026-12-14 · compilação 20261214161651

### Correções

- A barra voltou a preencher toda a altura reservada pelo Windows. O recorte introduzido na 2.3.12 deixava uma faixa do papel de parede visível acima do Explorador de Arquivos maximizado e reduzia o tamanho dos ícones.

## [2.3.13] - 2026-12-14 · compilação 20261214160744

### Correções

- O fundo adaptativo acompanha o degradê visível da barra de título mesmo quando o aplicativo clareia o Mica. Isso evita uma diferença de tom na junção com janelas como a do Codex.

## [2.3.12] - 2026-12-14 · compilação 20261214155901

### Correções

- Quando o Explorador de Arquivos maximizado desenha os botões da janela dentro da área reservada à barra, o WinStatusBar libera a faixa sobreposta para que os botões apareçam por inteiro e recebam cliques.

## [2.3.11] - 2026-12-12 · compilação 20261212040509

### Correções

- O histórico reconhece apenas arquivos de conversa válidos. A confirmação mostra o total real e preserva conversas alteradas depois da contagem, conflitos de sincronização e arquivos de outros aplicativos.
- Resumos atrasados preservam as mensagens mais recentes. A limpeza da área de transferência mantém os itens copiados ou fixados enquanto a confirmação estava aberta.
- A restauração do OneDrive continua após reiniciar a barra e reaplica as preferências assim que elas chegam.
- A área de transferência tenta carregar o histórico de novo se a pasta estiver indisponível. A fila de espera tem limites de memória e quantidade, e o limite de disco passa a valer assim que uma cópia termina.
- O gráfico de rede mostra o último minuto mesmo com intervalos de coleta diferentes. Consultas lentas à IA local e aos sensores deixam de bloquear um ciclo inteiro. Painéis desativados deixam de fazer leituras antecipadas.
- O painel de CPU reutiliza a leitura total da barra e evita uma consulta adicional por núcleo.

## [2.3.10] - 2026-12-11 · compilação 20261211135308

### Correções

- A pílula arco-íris da barra anima o ícone de qualquer IA enquanto ela trabalha, incluindo Gemini, Antigravity, Copilot e Lenovo Qira.

## [2.3.9] - 2026-12-11 · compilação 20261211134443

### Correções

- As cotas do Antigravity exibem a janela de 5 horas antes da semanal em cada grupo de modelos.

## [2.3.8] - 2026-12-11 · compilação 20261211131236

### Correções

- A barra consulta a cota pelo comando do Antigravity que aguarda a autenticação. O indicador continua visível durante falhas de leitura e avisa quando é preciso entrar de novo.
- As cotas do Antigravity mostram qual é a janela de 5 horas e qual é a semanal. Tarefas em execução no aplicativo Antigravity também aparecem no menu de agentes.

## [2.3.7] - 2026-12-05 · compilação 20261206001706

### Correções

- A cota do Codex aparece logo depois de instalar o Codex: com o Codex ausente, a barra procura de novo a cada 2 minutos, em vez de esperar cada vez mais.
- "Sair" e "Entrar" da conta do Codex encontram o CLI também pelo PATH e pelo app Codex da Store; se não acharem, a janela mostra onde procurou.

## [2.3.6] - 2026-12-05 · compilação 20261205234343

### Correções

- O fim da barra não fica mais branco: a janela da barra não pinta mais o fundo branco padrão e é redesenhada inteira sempre que é posicionada.
- A barra não pisca mais: a tentativa de correção da 2.3.5 refazia o fundo a cada mudança de tamanho e foi removida.

## [2.3.5] - 2026-12-05 · compilação 20261205195400

### Correções

- O fim da barra não fica mais branco depois de mudar a resolução, a escala ou o monitor: o fundo transparente passa a acompanhar a nova largura da barra.

## [2.3.4] - 2026-12-05 · compilação 20261205144555

### Correções

- O painel da área de transferência abre na hora logo depois de a barra iniciar: a janela, o botão e o Win+V ficam prontos antes do histórico, que é carregado em segundo plano ("Carregando histórico…"). Antes, o botão não abria nada por até 1 minuto.
- Aplicar os limites do histórico não trava mais o painel: os arquivos dos itens removidos são apagados em segundo plano.
- Pasta do Claude Code movida com `CLAUDE_CONFIG_DIR` (por exemplo, para outro disco): a barra passa a ler a conta e a retomar as sessões em andamento dessa pasta, e não mais de `%USERPROFILE%\.claude`.

### Alterado

- Histórico limitado a 500 itens por padrão, também nas instalações que estavam sem limite (os mais antigos são apagados; fixados nunca). Dá para mudar em Configurações › Área de transferência.

## [2.3.3] - 2026-12-05 · compilação 20261205143654

### Correções

- Área de transferência sempre disponível: o Win+V e o botão abrem o painel na hora. A leitura do que foi copiado passou para uma thread própria; antes, um programa lento para entregar a cópia (navegador ou app Electron ocupado) travava a barra e o painel só abria uns 20 s depois.
- Abertura do histórico muito mais rápida: um índice único substitui a leitura de milhares de arquivos (30 a 70 s com o disco frio). Um clique no botão durante a abertura não se perde mais: o painel abre assim que fica pronto.

## [2.3.2] - 2026-12-05 · compilação 20261205040454

### Removido

- Removidos o painel de IAs detectadas e a ligação com o seletor de modelos do Codex. Ao iniciar, a barra desfaz a ligação de versões anteriores. A verificação de modelos continua disponível para a barra e o suplemento do Office.

## [2.3.1] - 2026-12-05 · compilação 20261205034501

### Correções

- Corrigida a falha ao criar o catálogo de modelos durante a ligação com o Codex ("The node already has a parent.").

## [2.3.0] - 2026-11-29 · compilação 20261129192702

### Adicionado
- Menu "…" da barra: opção "Reiniciar WinStatusBar", que fecha a barra pelo caminho normal e abre de novo em seguida.

### Alterado
- Atalhos da barra com tamanho óptico igual: cada glifo tem um tamanho próprio para que pasta, documento, download, Gerenciador de Tarefas, Configurações e área de transferência pareçam do mesmo tamanho e peso.
- Ícone da Microsoft Store redesenhado: nítido, com o mesmo traço dos outros atalhos, corpo do tamanho do ícone do Gerenciador de Tarefas e a alça da sacola acima, como no ícone oficial.

### Corrigido
- Barra parada por cerca de 3 s logo depois de aparecer: os serviços da abertura ligam um de cada vez, com a barra pintando e respondendo entre eles, e o histórico da área de transferência e os emojis carregam em segundo plano. Medido neste PC: de 3,2 s para 0,45 s.

## [2.2.0] - 2026-11-23 · compilação 20261123115945

### Adicionado
- Hardware › Sensores de hardware: opção para ler CPU, memória, GPU e temperaturas pelo LibreHardwareMonitor com o driver PawnIO, o mesmo conjunto do Lenovo Legion Toolkit. Ligada, ela substitui as leituras do Windows item por item: uso, frequência média dos núcleos e núcleo mais rápido da CPU, memória em uso, atividade e memória da GPU e as temperaturas. O que ela não ler continua vindo do Windows. Fica desligada por padrão.
- Ao ligar, a barra confere o que falta: reaproveita o PawnIO se outro programa já o instalou (por exemplo, o Legion Toolkit), oferece instalar só o driver pelo pacote oficial do winget e autoriza ou renova o leitor protegido, com uma autorização do Windows. O LibreHardwareMonitor roda no leitor protegido, só enquanto a opção está ligada.

## [2.1.10] - 2026-11-22 · compilação 20261122102346

### Corrigido
- Login do Claude Code que caía sozinho (e com ele as cotas do Claude): a verificação automática de modelos do Codex e a renovação pela barra abriam o Claude Code escondido e o encerravam à força. Quando isso acontecia no meio de uma renovação do login, o código novo se perdia e o Claude Code apagava o login do PC no uso seguinte. Agora a barra nunca encerra o Claude Code à força: fecha a entrada e espera ele sair sozinho.
- Com o login vencendo (até 6 min do fim, a mesma margem em que o Claude Code renova), a barra não abre mais o Claude Code para ler a lista de modelos: usa a lista guardada e deixa o próprio Claude renovar.
- Login já apagado pelo Claude Code: a cota mostra "Entre novamente" sem abrir o Claude Code a cada 5 minutos.
- Acompanhamento de tarefas: no máximo uma dedução do roteiro a cada 10 min somando todas as conversas, e nenhuma enquanto uma análise estiver rodando no Editor de Relatórios.

## [2.1.9] - 2026-11-21 · compilação 20261121164149

### Corrigido
- O renomeador automático roda a cada hora, processa até cinco conversas por rodada e espaça os pedidos ao serviço. Ao receber HTTP 429, encerra a rodada e aguarda antes de tentar novamente.

## [2.1.8] - 2026-11-21 · compilação 20261121143015

### Corrigido
- Créditos do Copilot em PCs com o Copilot conectado: a leitura desistia depois de 5 s na página de login da Microsoft, antes de o redirecionamento automático terminar. Agora espera até 25 s e só considera "sem login" quando a página pede senha, código ou conta.
- Quando a página de créditos pede login de novo, o painel do Copilot mostra o aviso e o botão Entrar, que abre a página para entrar uma vez. Antes não havia como fazer esse login pela barra.

## [2.1.7] - 2026-11-21 · compilação 20261121141458

### Corrigido
- Cota do Claude parada por quase uma hora: depois de um bloqueio de consultas (HTTP 429), a espera dobrava até 60 min e continuava depois de reabrir a barra. Agora fica entre 5 e 15 min.
- Cota do Copilot: quando a Microsoft pede para entrar de novo (por exemplo, com o código do autenticador), a barra parava de consultar para sempre. Agora tenta de novo a cada 30 min e volta sozinha depois do login.
- Login do Antigravity não reconhecido: com a leitura "sem login", a barra só conferia de novo em 30 min, inclusive depois de reiniciar. Agora confere a cada 3 min, sempre em silêncio, sem abrir abas.

## [2.1.6] - 2026-11-21 · compilação 20261121140123

### Corrigido
- O acompanhamento de tarefa gasta bem menos cota do Codex quando a conversa não registra plano:
  - o roteiro é deduzido pelo modelo leve (GPT-6-Luna), não mais pelo modelo padrão, que se descreve como "Fast";
  - a primeira dedução sai logo; as seguintes esperam a conversa parar (60 s sem mudanças ou turno encerrado), com no mínimo 5 minutos entre elas e no máximo 12 por conversa;
  - a chamada usa instruções curtas no lugar das instruções de programação do Codex.
- O intervalo mínimo entre resumos agora vai de 5 a 30 minutos. Valores menores salvos antes passam para 5 minutos.

## [2.1.5] - 2026-11-21 · compilação 20261121033326

### Corrigido
- A consulta de cota do Antigravity não abre abas de login em segundo plano. O botão Entrar continua disponível.
- A opção de manter o hotspot ligado desativa a suspensão por inatividade do Windows para evitar desligamentos e reativações periódicos.

## [2.1.4] - 2026-11-18 · compilação 20261118225104

- O seletor informa quando exibe o último catálogo disponível após uma falha de consulta.

## [2.1.3] - 2026-11-18 · compilação 20261118191725

### Corrigido
- A verificação dos modelos remove as opções da conta anterior quando a conta ativa informa seu catálogo.

## [2.1.2] - 2026-11-18 · compilação 20261118165058

### Corrigido
- O reparo preserva o catálogo do Codex quando o Codex-LB é o provedor ativo.

## [2.1.1] - 2026-11-17 · compilação 20261117235214

### Corrigido
- O seletor personalizado do Codex consulta os modelos atuais da conta OpenAI, preservando entradas e configurações existentes. Falhas de rede não removem modelos; novos modelos entram também na primeira sincronização.

## [2.1.0] - 2026-11-17 · compilação 20261117145423

### Adicionado
- Configurações › Rede › "Manter hotspot sempre ligado": liga o hotspot móvel do Windows ao entrar no PC e religa em até 30 segundos sempre que ele desligar. Desligar o hotspot pela barra desativa a opção.

## [2.0.10] - 2026-11-17 · compilação 20261117134344

### Alterado
- Painel de rede: botões em duas linhas de largura igual (Ethernet e Teste de velocidade; Wi-Fi, Bluetooth e Hotspot). O botão Ethernet fica sempre visível e desativado sem cabo conectado.

## [2.0.9] - 2026-11-17 · compilação 20261117130015

### Corrigido
- Painel de rede: os botões Wi-Fi, Bluetooth e Hotspot ficam do mesmo tamanho e o Hotspot não é mais cortado na borda.

## [2.0.8] - 2026-11-17 · compilação 20261117025853

### Corrigido
- Cota do Claude parada: quando o login do Claude Code vence, a barra pede a renovação ao próprio Claude Code (`claude auth status`) e volta a consultar.
- Barra transparente com uma cor de texto só: mede o papel de parede atrás de todas as partes e escolhe branco ou preto pelo melhor contraste no ponto mais difícil.

## [2.0.7] - 2026-11-16 · compilação 20261116102139

### Corrigido
- Login do Claude Code que sumia sozinho: com o acesso do Claude Code vencido, o acompanhamento de tarefas da barra chamava o Claude Code a cada poucos minutos, e cada chamada tentava renovar o login ao mesmo tempo que o Claude aberto. A renovação falhava e o Claude Code apagava o login do PC. Agora a barra não chama o Claude Code enquanto o acesso estiver vencido e espera o próprio Claude renovar.

## [2.0.6] - 2026-11-15 · compilação 20261116023730

### Corrigido
- Painéis de GPU, memória, rede e bateria abrem com tudo preenchido no clique. O que demorava (dados do driver e do DirectX da GPU, pentes de memória, adaptador de rede, aplicativos que mais usam a rede e a memória, detalhes e histórico da bateria) passa a ser lido em segundo plano 15 s depois de a barra abrir e a cada 10 minutos; ao abrir, o painel mostra o último resultado e atualiza por trás.

## [2.0.5] - 2026-11-15 · compilação 20261116021306

### Corrigido
- Barra: o realce cinza ao passar o mouse tem a mesma altura em todos os blocos. Os blocos de cota eram mais baixos que os de rede, CPU, RAM, GPU, bateria e tarefa.

## [2.0.4] - 2026-11-15 · compilação 20261116020431

### Corrigido
- Barra: o tamanho da letra fica fixo. Ele é calculado uma vez para a tela (largura e escala), o idioma e os blocos visíveis, com folga para os números variarem, e só é refeito quando um desses muda. Antes era recalculado a cada 3 segundos e a letra trocava de tamanho sozinha. Se algum texto crescer além da folga, a letra diminui um degrau e fica assim, sem cortar informação.

## [2.0.3] - 2026-11-15 · compilação 20261116015747

### Adicionado
- Painel de tarefas: a linha do Claude mostra a Claude API ao lado do plano ("API usado US$ …", como a OpenAI API na linha do Codex), lida em segundo plano dos relatórios da Anthropic. Só aparece com uma chave da Anthropic salva no cartão Claude Code.

## [2.0.2] - 2026-11-15 · compilação 20261116014801

### Corrigido
- Barra: a caixa "Pergunte à sua IA" fica fixa no centro exato da tela. Cada lado da barra se ajusta à sua metade (primeiro diminuem os espaços, depois o texto, por igual na barra inteira); a caixa só sai do centro se nem o menor tamanho de texto couber.

## [2.0.1] - 2026-11-15 · compilação 20261116014103

### Corrigido
- Barra: a caixa "Pergunte à sua IA" voltou ao centro exato. O bloco da tarefa continua o maior, mas só com o espaço que sobra na metade esquerda; a caixa só sai do centro quando um lado realmente não cabe.

## [2.0.0] - 2026-11-15 · compilação 20261116013255

### Adicionado
- Chaves de API no próprio cartão de cada conta (Configurações › IAs e contas): o Claude Code e o Codex ganham a chave de conversa e a chave administrativa, cada uma com a caixa mostrando a chave salva em bolinhas e os botões Salvar/Atualizar (a chave é conferida antes de gravar) e Remover.
- Claude API: com a chave de conversa da Anthropic salva, "Claude API" aparece no seletor de IA da barra, como a "OpenAI API".
- Menu de cotas do Claude: nova coluna "Claude API", com tokens e gastos dos últimos 30 dias pelos relatórios oficiais da Anthropic (exige a chave administrativa). Só aparece com uma chave da Anthropic configurada.

### Alterado
- A chave administrativa da OpenAI saiu de "Uso e gastos da API OpenAI" e foi para o cartão do Codex.
- Barra: cada bloco de cota tem só a largura do próprio texto, e o bloco da tarefa em andamento é sempre o maior.

## [1.23.3] - 2026-11-15 · compilação 20261116012340

### Corrigido
- Painéis de Wi-Fi, CPU, memória, GPU e bateria: nenhuma linha quebra mais em duas e nenhum texto é encurtado. Cada painel fica com a largura que os textos pedem (no mínimo a de antes), sem espaço vazio sobrando. Os rótulos das leituras não aparecem mais repetidos.
- Barra: o bloco da tarefa em andamento é sempre o maior da barra, e nos blocos de cota o nome e a porcentagem ficam lado a lado (a folga vai para o fim do bloco).

## [1.23.2] - 2026-11-15 · compilação 20261116005844

### Corrigido
- Painéis de CPU, GPU, memória, rede e bateria: as especificações à direita voltaram a aparecer inteiras. Um valor longo à esquerda (como a velocidade com o núcleo mais rápido) espremia essa coluna, o texto quebrava letra por letra e o painel ficava alto, vazio e cortado. Agora as duas colunas têm largura fixa na proporção 3:2 e os textos só quebram entre palavras. A velocidade da CPU fica numa linha: "3,14 GHz (pico: 3,93 GHz)".

## [1.23.1] - 2026-11-15 · compilação 20261116004237

### Corrigido
- Títulos dos chats: conversas antigas e fixadas fora do formato "DD/MM/AAAA - Tema - Assunto" agora também são renomeadas (antes só as dos últimos 7 dias e as mais recentes da lista). A rodada automática renomeia até 30 por vez; "Renomear agora" renomeia todas.
- Conversas que começam só com um cumprimento e respostas do modelo sem o separador não ficam mais sem título.

## [1.23.0] - 2026-11-15 · compilação 20261115234853

### Adicionado
- Títulos dos chats do ChatGPT e do Codex: botão "Renomear agora" em Configurações › Modelos, para fazer uma rodada na hora.

### Alterado
- A renomeação automática passa a vir ligada em todas as instalações, inclusive nas existentes (uma vez; quem desligar depois continua desligado). Chats que já estão no formato "DD/MM/AAAA - Tema - Assunto" nunca são alterados.

## [1.22.0] - 2026-11-15 · compilação 20261115233202

### Adicionado
- Títulos dos chats: a opção de Configurações › Modelos agora também renomeia as conversas locais do Codex (app e CLI, inclusive as de projetos) para "DD/MM/AAAA - Tema - Assunto", pelo próprio Codex, sem editar os arquivos dele. Subagentes, execuções automáticas e conversas da barra ficam como estão.

## [1.21.0] - 2026-11-15 · compilação 20261115230714

### Adicionado
- Títulos dos chats do ChatGPT: nova opção em Configurações › Modelos que, a cada 10 minutos, renomeia os chats novos do ChatGPT (site, app do Windows e celular) para "DD/MM/AAAA - Tema - Assunto". O título é gerado pelo modelo mais leve da sua conta, com o login do Codex que a barra já usa para a cota. Vem desligada.

## [1.20.10] - 2026-11-15 · compilação 20261115170402

### Corrigido
- Barra: todos os módulos e atalhos ficam visíveis 100% do tempo; nada vai mais para o menu "…". Quando um lado precisa de mais espaço, a caixa "Pergunte à sua IA" se desloca para o lado que tem sobra em vez de esconder ferramentas, e a tarefa atual usa a largura que sobrar.
- Cotas de IA: os blocos do Codex, Claude, Gemini e demais têm agora a mesma largura, e o realce ao passar o mouse fica igual em todos.

## [1.20.9] - 2026-11-15 · compilação 20261115152956

### Corrigido
- Barra: logotipos do Codex, Claude, Gemini, Copilot e Qira gerados no tamanho exato em que aparecem, com redução de alta qualidade. Ficam nítidos, sem borrado nem serrilhado.
- Claude: a barra não renova mais o login do Claude Code por conta própria. A renovação trocava o código de acesso e um Claude Code já aberto acabava apagando o login do PC. Agora só o Claude Code renova.

## [1.20.8] - 2026-11-15 · compilação 20261115151606

### Corrigido
- Barra: um só tamanho de letra em todos os módulos. Quando falta espaço, o texto diminui por igual nos dois lados (antes só os da direita encolhiam).
- Barra: mesmo respiro e mesmo espaço entre ícone e texto em todos os módulos, inclusive nas cotas de IA.
- CPU e GPU: a primeira linha não mistura mais dois tamanhos de letra; a segunda linha da bateria segue o padrão dos outros módulos.

## [1.20.7] - 2026-11-15 · compilação 20261115150548

### Corrigido
- Antigravity: o cartão não mostra mais "Sem login no agy" logo depois de o PC acordar. O agy diz isso enquanto a rede volta; agora a barra mantém o login e confere de novo em 2 minutos.

## [1.20.6] - 2026-11-15 · compilação 20261115145613

### Corrigido
- Barra: texto 1 px maior, mais suave.
- Bateria: ícone e porcentagem menores, com o ícone centralizado sobre a porcentagem.

## [1.20.5] - 2026-11-15 · compilação 20261115144013

### Corrigido
- Bateria: ícone um pouco menor, no tamanho dos outros ícones da barra.

## [1.20.4] - 2026-11-15 · compilação 20261115142841

### Corrigido
- Bateria: o ícone agora é o mesmo da bandeja do Windows 11 (fonte do sistema), nítido em todos os estados; verde na tomada, vermelho crítico.

## [1.20.3] - 2026-11-15 · compilação 20261115140303

### Corrigido
- Barra: texto na fonte Segoe UI e no peso normal, iguais aos do Explorador, sem serrilhado.

## [1.20.2] - 2026-11-15 · compilação 20261115133403

### Corrigido
- Bateria: a porcentagem fica abaixo do ícone, no mesmo tamanho.
- Bateria: ícone desenhado sem reescala, nítido em todos os estados.

## [1.20.1] - 2026-11-14 · compilação 20261115003743

### Corrigido
- Barra: espaços menores entre os blocos; os blocos da direita agora ficam junto da caixa "Pergunte à sua IA", com o mesmo espaço da esquerda, e os atalhos continuam na borda direita.
- Rede: o ícone do Wi-Fi ganhou 2 px de distância da caixa da IA.
- Bateria: o tempo aparece sem a palavra "restantes" (ex.: "≈ 26 min").

## [1.20.0] - 2026-11-14 · compilação 20261115000936

### Adicionado
- CPU: a barra mostra também o clock do núcleo mais rápido depois da média de todos os núcleos (a mesma que o Gerenciador de Tarefas exibe), por exemplo "2,71 GHz / 4,63 GHz". O valor também aparece na dica e no painel da CPU.

### Alterado
- CPU: a utilização (%) passou para o título do bloco, antes da temperatura ("CPU · 57 % · 70 °C").

## [1.19.0] - 2026-11-14 · compilação 20261114211049

### Adicionado
- Cota do Google Antigravity na barra: em Configurações › Ordem das IAs, o interruptor "Cota na barra" do Antigravity agora pode ser ligado. O bloco mostra o limite semanal de cada grupo de modelos (Gemini; Claude e GPT), lido a cada 30 min da tela /usage do agy, e o clique abre os detalhes com a renovação de cada grupo e o botão "Atualizar agora".

## [1.18.0] - 2026-11-14 · compilação 20261114202511

### Adicionado
- Painel de rede: o botão "Hotspot móvel" abre um menu na própria barra, como em Configurações do Windows: ligar e desligar, de qual conexão compartilhar a Internet, nome, senha e banda da rede (com "Editar"), dispositivos conectados e o QR code para conectar pelo celular. O link para as Configurações do Windows continua no fim do menu.

## [1.17.0] - 2026-11-14 · compilação 20261114201248

### Adicionado
- Painel de rede: lista "Aplicativos que mais usam a rede", com os 5 aplicativos que mais recebem e enviam agora (média dos últimos 3 s), atualizada a cada 2 s. Os números vêm dos eventos de rede do Windows, lidos pelo auxiliar de sensores com permissão de administrador (o mesmo da temperatura da CPU); na primeira vez, o painel pede para autorizar ou renovar essa permissão.
- Uso da CPU de cada aplicativo na lista de aplicativos, somado dos processos dele (100% = todos os núcleos).

### Alterado
- A lista de aplicativos abertos (com a pesquisa de processos e "Finalizar tarefa") saiu do painel da CPU e foi para o painel da memória.

### Corrigido
- Executor da barra: com a Área de Trabalho, Documentos ou Imagens movidos pelo OneDrive, um arquivo pedido na pasta Desktop do perfil ia para uma pasta que não aparece na tela. Agora o caminho vai para a pasta real, e as IAs recebem os caminhos reais dessas pastas.

## [1.16.1] - 2026-11-14 · compilação 20261114193154

### Corrigido
- Google Antigravity: um modelo escolhido que saiu da lista do agy (por exemplo, Claude e GPT-OSS, que deixam o plano Starter em 18/11/2026) volta sozinho para o modelo padrão no chat, em vez de falhar a cada envio.
- Google Antigravity: o erro de modelo fora do plano aparece em português, com a orientação de escolher outro modelo.

## [1.16.0] - 2026-11-14 · compilação 20261114191823

### Alterado
- Google Antigravity virou uma IA própria da barra: tem a sua linha "Google Antigravity" na escolha de IA do chat (antes os modelos ficavam dentro do seletor do Gemini) e a sua linha no menu de agentes, com um anel de limite semanal para cada grupo de modelos (Gemini; Claude e GPT), o tempo até renovar e o plano. A linha do Gemini volta a mostrar só as cotas do Gemini. Ele também entra na ordem das IAs em Configurações › Cotas e tarefas.

## [1.15.0] - 2026-11-14 · compilação 20261114190753

### Adicionado
- Cota do Google Antigravity: o limite semanal restante de cada grupo de modelos (Gemini; Claude e GPT) aparece na linha do Gemini no menu de agentes e na dica das cotas do Gemini, com o tempo até renovar. É lido a cada 30 minutos da tela /usage do próprio agy, aberto sem janela; a leitura não gasta cota.
- Cartão "Google Antigravity" em Configurações › IAs e contas: conta e plano do login do agy (separado do Gemini da barra), cota semanal, "Atualizar agora", "Entrar" e "Trocar de conta" (abrem o agy num terminal) e "Instalar…" (winget) quando o agy não está no PC.

## [1.14.0] - 2026-11-14 · compilação 20261114183948

### Adicionado
- Google Antigravity como IA, pelo CLI oficial (agy) com a sua conta Google. Os modelos liberados para a conta (hoje Gemini 3.8 Flash, Claude Sonnet 4.6, Claude Opus 4.6 e GPT-OSS 120B) são lidos do próprio agy, então os novos entram e os que saem da conta saem na verificação de modelos.
  - No Codex: aparecem no seletor como "Antigravity — …". Respondem em texto e podem ler a pasta da conversa; não editam arquivos nem rodam comandos (quem executa as ações é o Codex, como nas outras IAs da barra).
  - No chat da barra: aparecem no seletor de modelo do Gemini como "Antigravity — …". Sem o lápis, só leitura; com o lápis, editam arquivos, mas não rodam comandos; com o acesso amplo ao PC, tudo liberado. A conversa continua no mesmo chat do Antigravity.
  - As permissões valem só para cada pedido e não mudam as configurações do agy.

## [1.13.3] - 2026-11-14 · compilação 20261114182431

### Corrigido
- Verificar e atualizar modelos: os modos do Gemini e do Copilot pela conta agora são testados um a um, e os que exigem assinatura no site (por exemplo, "Código e análise", do Gemini 4 Argon) saem do seletor do Codex e do chat da barra, com o motivo na lista de recusados. Antes, o modo pago continuava na lista e só falhava ao enviar. A oferta de assinatura é sempre fechada com "Agora não", e o modo que estava escolhido no site volta no fim.
- Quando um modo do site não é encontrado ao enviar, o log registra o que o menu mostrava, para diagnóstico.

## [1.13.2] - 2026-11-14 · compilação 20261114175709

### Corrigido
- Codex: conversas muito longas (mais de 64 MB, por exemplo com muitas imagens) deixam de falhar com "413 Payload Too Large" no encaminhador da barra, inclusive no /compact. Com os modelos da sua conta, o pedido grande segue em fluxo, sem mudança, para a OpenAI ou o Ollama; só as IAs da barra continuam limitadas a 64 MB e avisam para começar uma conversa nova.

## [1.13.1] - 2026-11-13 · compilação 20261113130704

### Corrigido
- Teste automático de velocidade: a unidade aparece nos dois valores, como em "D 96,7 Mb/s · U 99,3 Mb/s".

## [1.13.0] - 2026-11-13 · compilação 20261113130130

### Adicionado
- Teste automático de velocidade a cada 10 minutos: no painel de rede, a linha "Teste automático", abaixo da taxa do link, mostra D (download), U (upload) e o ping do último teste e há quanto tempo ele foi feito. É um teste leve, de no máximo cerca de 16 MB, e fica pausado em rede limitada (plano de dados, roaming ou celular roteado por USB), sem internet, com a tela apagada e durante o teste manual. Ele é ligado e desligado junto com o teste de velocidade em Configurações.
- Pesquisa de processos no painel da CPU: a caixa abaixo de "Aplicativos" procura em todos os processos, inclusive os ocultos e os em segundo plano, pelo nome do executável, pela descrição ou pelo título da janela. "Finalizar tarefa" encerra todos os processos daquele executável, depois de confirmar. Os processos essenciais do Windows aparecem na pesquisa, mas não podem ser finalizados por ela.

### Corrigido
- Lista de aplicativos: o Explorador de Arquivos e as janelas do shell voltam a ser tratados como protegidos (sem o encerramento forçado), e o teclado virtual e o painel de emojis deixam de aparecer como aplicativos.

### Alterado
- Win+V: registro no log de quanto tempo a barra leva para atender o atalho e de por que o painel fechou, para diagnosticar quando ele não abre.

## [1.12.3] - 2026-11-12 · compilação 20261112143828

### Corrigido
- Colar um item da área de transferência (Win+V) no app de origem: a barra devolve o foco ao app antes de fechar o painel e só envia o Ctrl+V quando ele está de fato à frente. Antes, o painel fechava primeiro, o Windows às vezes ativava outra janela e o Ctrl+V caía no lugar errado ou em lugar nenhum. Em apps abertos como administrador, que o Windows protege, o item fica pronto para o seu próprio Ctrl+V.
- Win+V que às vezes não abria o painel: quando o Windows recusa o foco, a barra tenta de novo e, se ainda falhar, mostra o painel por cima de tudo, em vez de deixá-lo atrás da janela atual. O atalho também volta mais rápido (em até 5 s, antes 30 s) quando o Windows desliga o gancho do teclado por conta própria.
- Sombra da cápsula dos seletores e do campo do chat: segue os cantos arredondados, sem o borrão escuro e os cantos cortados.

## [1.12.2] - 2026-11-12 · compilação 20261112141822

### Corrigido
- Seletor de modelo do chat no modo "Gemini · chave de API": os modelos que o Google recusa para a sua chave (aposentados, como o Gemini 2.5, ou sem acesso no plano, como o Gemini 4 Argon e o 4 Carbon) saem da lista, como já saíam do Codex e do suplemento do Office. Antes, esse seletor lia a lista do Google direto e mostrava todos.
- Uma escolha de modelo guardada que saiu da lista volta ao modelo padrão, e um pedido pelo Gemini CLI recusado pelo Google tira o modelo da lista na hora.

## [1.12.1] - 2026-11-12 · compilação 20261112140401

### Alterado
- Texto da barra em Semibold nos títulos e nos valores (velocidade da rede, GHz, GB, porcentagens). No Medium os valores pequenos ainda pareciam finos; o tamanho não mudou, então a barra não fica mais larga.

## [1.12.0] - 2026-11-12 · compilação 20261112133228

### Adicionado
- Brilho no chat ao passar o mouse: botões e pílulas acendem de leve na cor de destaque do Windows enquanto o mouse está em cima; a pílula ligada mostra também um traço de destaque embaixo. Em repouso ficam iguais aos controles nativos do WinUI 3. Sem brilho quando as animações do Windows estão desligadas ou no Alto Contraste.

### Alterado
- Visual do chat refinado no estilo WinUI 3 / Fluent: todos os botões redondos, seletores de IA, projeto e modelo juntos numa cápsula com divisórias finas, ferramentas reagrupadas (anexar, Contexto, Web, Editar … opções, ditado, voz, enviar), botão de enviar no estilo de destaque nativo e um pequeno avatar nas respostas.
- A caixa de mensagem mantém o formato original e ganhou uma sombra leve por fora, para dar profundidade sobre o acrílico.
- Menus do chat (destino, anexar, opções, voz, continuar, projeto, modelo) e o seletor de esforço com cantos concêntricos.
- O chat acompanha a troca de tema do Windows mesmo aberto.

### Corrigido
- Texto da barra mais encorpado de verdade: o peso 450 da versão 1.11.0 era recusado pelo WinUI e a barra continuava no peso Normal. Agora usa o peso Medium.

## [1.11.0] - 2026-11-12 · compilação 20261112124208

### Adicionado
- Modelos que respondem de verdade: a verificação de modelos manda um pedido curto de teste a cada modelo das APIs com chave (Gemini pela chave, DeepSeek, Grok e APIs próprias). Os que o serviço recusa (aposentados ou sem acesso no seu plano, como o Gemini 2.5 Pro, que o Google tirou de chaves novas) saem das listas da barra, do Codex e do suplemento do Office, com o motivo em Configurações › Codex e modelos. Os que estão só sem cota agora continuam na lista e aparecem marcados.
- Um pedido recusado do mesmo jeito no uso também tira o modelo na hora, e a mensagem explica o motivo.
- Sincronização automática: o encaminhador verifica os modelos sozinho a cada 6 horas (e 3 minutos depois de abrir, se a última verificação tiver mais de 6 horas). O suplemento do Office relê a lista a cada 2 minutos.

### Corrigido
- Claude no Codex com comandos: programas instalados com a barra já aberta (por exemplo o adb do Android) ficavam invisíveis para o Claude, que passava minutos procurando ou tentando instalar o que já estava no PC. O Claude, o Codex e o Gemini CLI agora recebem o PATH atual do Windows a cada pedido.
- Erros do Google em forma de lista (`[{"error": …}]`) mostravam só "HTTP 404"; agora aparece o motivo.

### Alterado
- Texto da barra um pouco mais encorpado (peso 450 da Segoe UI Variable, entre o Normal e o Medium).

## [1.10.4] - 2026-11-11 · compilação 20261112004236

### Corrigido
- Entrada no Windows: a barra se desenha antes de começar as leituras (CPU, GPU, bateria, temperaturas, cotas, Codex, Claude Code e conversas), que agora ligam logo depois da primeira pintura. No logon, essas leituras disputavam o disco e o processador com a barra.
- Entrada no Windows: a barra abre com prioridade acima do normal e volta ao normal assim que os serviços ligam, para não perder a disputa com os outros programas que sobem junto.

### Alterado
- O registro da abertura separa o tempo do .NET e o do WinUI e lista as bibliotecas carregadas antes de a barra aparecer.

## [1.10.3] - 2026-11-11 · compilação 20261112001012

### Corrigido
- Entrada no Windows: a barra aparece bem antes. Ela já era aberta junto com o Explorer, mas só se desenhava depois de ligar o Codex, a ponte de modelos, as sessões do Copilot, Gemini e Qira, o histórico da área de transferência e o atalho da barra de comando; no logon isso levava cerca de 30 s. Agora a barra aparece primeiro e esses serviços ligam logo em seguida.
- A barra deixou de carregar, a cada abertura, ícones do Gerenciador de Tarefas, das Configurações e da Microsoft Store que não eram exibidos. No logon, eles esperavam o Windows montar a lista de aplicativos.

### Alterado
- O registro da barra grava, a cada abertura, quanto tempo levou cada etapa ("Abertura em … s").

## [1.10.2] - 2026-11-11 · compilação 20261111193117

### Corrigido
- Codex: a janela de contexto declarada para as IAs da barra passa de 10 milhões para 2 milhões de tokens. Continua acima da de qualquer modelo da OpenAI (a troca de modelo segue sem compactar), mas uma conversa muito longa volta a ser compactada pelo Codex antes de o pedido passar do limite de 64 MB do encaminhador.
- Codex: um pedido grande demais para o encaminhador mostra "Conversa grande demais… Use /compact ou comece uma conversa nova", em vez de "Invalid compressed request".

## [1.10.1] - 2026-11-11 · compilação 20261111191845

### Corrigido
- Codex: trocar para uma IA da barra (Gemini, Copilot, Gemini pela API…) no meio de uma conversa longa, por exemplo depois que a cota do modelo anterior acabou, gerava uma série de erros "Você atingiu seu limite de uso" e "Otimização interrompida", qualquer que fosse o modelo escolhido. As IAs da barra passam a declarar ao Codex uma janela de contexto grande (o encaminhador já decide o que vai para cada IA), e o Codex deixa de compactar a conversa na troca.
- Codex: se o Codex ainda pedir uma compactação a uma IA da barra, o encaminhador responde no formato novo que ele espera, com um resumo da conversa; esse resumo é lido nos pedidos seguintes e vira mensagem comum se a conversa voltar para a OpenAI.

### Alterado
- Seletor de modelos do Codex: os modelos pela chave da API mostram o nome do modelo primeiro e a origem depois ("Gemini 3 Flash Preview · Google API"), para o nome não ser cortado.

## [1.10.0] - 2026-11-11 · compilação 20261111163307

### Adicionado
- Escolha por mim: quando não há nenhuma conta ou API disponível, a pergunta vai para a IA local (se estiver ligada) e, por fim, para o Lenovo Qira, em vez de parar num aviso.
- Escolha por mim: o Lenovo Qira pode ser escolhido quando o pedido cita o Qira ou depende de um recurso dele (com o Qira instalado e ligado).
- Escolha por mim: a escolha leva em conta o que cada IA faz, como ela é cobrada (assinatura, por uso ou sem custo por pedido), a cota usada do Claude e do Codex, os créditos do Qira e se há anexos, modo Editar ou pesquisa na web.

### Alterado
- Escolha por mim: só o começo de um pedido longo (2.000 caracteres) é enviado ao modelo que faz a escolha.
- Escolha por mim: as listas de modelos das contas e APIs são reaproveitadas por 5 minutos, e uma lista lenta não atrasa mais as outras.
- Uma conversa em IA local continua nela com Escolha por mim selecionado.

### Corrigido
- Escolha por mim: modelos Gemini maiores eram tratados como leves, porque "mini" aparece dentro de "gemini". O mesmo erro afetava o modelo usado no roteiro de tarefas.
- Escolha por mim: uma resposta do modelo auxiliar com cercas de código ou texto em volta era descartada e valia o destino padrão. Agora ela é lida e, se não servir, o próximo modelo auxiliar tenta.

## [1.9.0] - 2026-11-11 · compilação 20261111162310

### Adicionado
- IAs da barra em outros programas do PC: o encaminhador local (porta 11435) agora lista as IAs configuradas na barra (`/codexias/modelos`) para programas do próprio computador, como o suplemento "IA Local" do Word, Excel e PowerPoint, que passa a oferecer Gemini, DeepSeek, Grok, Lenovo Qira e as APIs próprias ao lado dos modelos locais. As chaves continuam só no Cofre de Credenciais do Windows.

### Alterado
- O encaminhador também roda com a ligação do Codex desligada quando um programa do PC usa as IAs da barra (marca `office.json`, gravada pelo próprio programa). Desligar a ligação com o Codex não o encerra nesse caso.

## [1.8.0] - 2026-11-11 · compilação 20261111152910

### Adicionado
- Memória das IAs sob demanda: escolher uma IA no chat não abre mais nada. A página oculta do Gemini e do Copilot e o Lenovo Qira só abrem quando você envia a pergunta, fecham pouco depois da resposta e, ao trocar de IA, os da anterior fecham na hora (o modelo da IA local também é liberado na troca).
- Configurações › IAs e contas › Memória: "Manter a IA aberta depois da resposta" (fechar logo, 1 minuto, 5 ou 15 minutos; padrão 1 minuto).
- Painel de rede: o botão do Hotspot móvel fica em destaque quando ligado e mostra quantos dispositivos estão conectados.
- Atalhos de voz (Chat da barra): o campo grava a combinação que você pressionar, em vez de exigir a digitação.
- Conectores do Claude: a lista lida em "Verificar" mostra cada conector com estado colorido (conectado, precisa de login, falhou), nome e origem; "Detectar" acrescenta de uma vez aos sempre permitidos os conectores conectados na conta.

### Alterado
- Lenovo Qira: a barra sobe o núcleo do Qira no primeiro pedido (resposta em cerca de 30 s com tudo fechado, poucos segundos nas seguintes) e encerra o Qira inteiro depois do uso, liberando de 1,8 a 2,5 GB. Só o Qira aberto pela barra é encerrado; com a janela do aplicativo Lenovo aberta, ele fica ligado.
- As IAs no Codex seguem a mesma regra e a mesma espera para as páginas ocultas e para o Qira.

### Corrigido
- Abrir o painel com o Qira escolhido iniciava (e às vezes reiniciava) o Qira inteiro sem nenhuma pergunta.
- As páginas ocultas do Gemini e do Copilot ficavam abertas por 15 minutos depois de cada resposta, e para sempre depois de fechar a janela de login ou de sair da conta.
- Cota do Codex: depois de uma atualização do app do Codex, a barra continuava procurando o programa na pasta da versão antiga e mostrava um erro em inglês até ser reiniciada. Agora ela acha a versão nova sozinha, e o erro ganhou explicação em português.

## [1.7.0] - 2026-11-11 · compilação 20261111140800

### Alterado
- Configurações reorganizadas: 13 páginas viraram 10. Geral, Barra e aparência, IAs e contas, Cotas e tarefas, Chat da barra, Codex e modelos, Hardware, Rede e bateria, Área de transferência e, no rodapé, Sobre e suporte.
- IAs e contas (página nova): o login, as chaves e os conectores de cada IA saíram do meio de "IA e tarefas" e ficam num lugar só, com a API própria ("Outra IA por chave").
- Barra e aparência: os botões de atalho ficam logo abaixo dos itens da barra, e a intensidade da cor fica junto do fundo.
- Chat da barra: todas as permissões num grupo (edição de arquivos, acesso ao PC e conectores); os atalhos de voz ganharam título.
- Cotas e tarefas: o que acompanhar, as cotas na barra e a tarefa na barra em três grupos; a integração do Claude Code e os outros programas de IA local foram para "Avançado".
- Hardware: os painéis de detalhes abrem a página; frequência das leituras e drivers de sensores ficam em "Avançado".
- Sobre e suporte reúne Atualizações, Diagnóstico e Sobre. "O que mudou" fica recolhido e só é montado ao abrir.
- Nomes mais claros: "Avisos do WinStatusBar", "Mostrar as cotas como", "Atualizar cotas agora", "Tipo de API", "Endereço do serviço (URL)", "Remover chave", "Instalar driver de um arquivo…", entre outros.
- Os atalhos da barra abrem a página certa: "Gemini · configurar…" e "Configurar" do menu de agentes levam a IAs e contas; "Configurações da IA…" leva a Chat da barra.
- Títulos das páginas, dos grupos e das opções novas traduzidos nos seis idiomas.

### Removido
- Opções repetidas: o interruptor da bateria (fica em "Itens da barra"), o segundo botão da pasta de dados, o segundo botão de login do Gemini e o "Entrar/Sair" do DeepSeek e do Grok, que fazia o mesmo que "Configurar chave…" e "Remover chave". Nenhuma preferência salva mudou.

### Corrigido
- Atualização: se a troca de arquivos falhasse, a barra fechava e reabria a cada minuto. Agora são 3 tentativas por compilação e depois uma espera de 6 horas; a barra volta a abrir mesmo se um passo final falhar, e a atualização espera uma resposta de IA em andamento.
- Preferências: um settings.json ilegível não zera mais tudo em silêncio (tenta a cópia de segurança e a do OneDrive antes do padrão).
- Claude Code: em perfis com espaço no caminho, a barra duplicava os próprios ganchos no settings.json do Claude a cada 10 minutos.
- Chat: Enter duas vezes não duplica a pergunta; um erro do Claude não é mais salvo como resposta; respostas por API não são cortadas em serviços como Azure e OpenRouter; a rolagem não puxa para o fim quando você rolou para cima.
- Barra: Alt+F4 não deixa mais a barra na tela com os painéis mortos; janelas antigas são liberadas da memória a cada troca de monitor.
- Executor: excluir ou sobrescrever em pasta de rede ou unidade removível é recusado (não há Lixeira ali); "encerrar processo" recusa as partes do Qira e a própria barra.
- IAs no Codex: o encaminhador é conferido a cada minuto e religado se cair; a continuação pela API tenta de novo depois de uma falha passageira de rede.
- "Atualizar cotas agora" mostra que está consultando; o intervalo e a forma de mostrar as cotas ficam disponíveis mesmo com o Codex e o Claude desligados.
- Chaves de API mascaradas no registro (log) da barra.

## [1.6.1] - 2026-11-11 · compilação 20261111033512

### Corrigido
- Menu da cota do Codex: o aviso de bloqueio da conta foi para o rodapé, junto das conversas paradas, num cartão separado das cotas, e ficou com duas linhas (motivo; quando volta e de onde veio a informação).
- Menu da cota: a barra de rolagem aparecia mesmo com espaço sobrando na tela (o limite de altura padrão do menu cortava em cerca de 760 pontos); agora o menu cresce até o fim da tela e só rola se não couber.

## [1.6.0] - 2026-11-11 · compilação 20261111031856

### Adicionado
- IAs da barra no Codex: Gemini e Copilot pela conta, APIs com chave, modelos locais e o Claude sem a opção de comandos agora trabalham nos arquivos. Eles pedem cada comando ou arquivo a gravar, e o próprio Codex executa, com as permissões da conversa e mostrando cada passo.
- Trocar de IA no meio de uma conversa do Codex: quem assume recebe o pedido original, os comandos e resultados de antes (de qualquer modelo), o aviso de que a resposta anterior foi interrompida e as regras do projeto (AGENTS.md).
- Configurações › Modelos: opção para ligar ou desligar o Continuar pela API.

### Alterado
- Menu da cota do Codex: as conversas paradas pela cota e o Continuar pela API foram para o rodapé, na largura das duas colunas (resumo e botão à esquerda, andamento à direita).

### Corrigido
- Compactar uma conversa do Codex com uma IA da barra não apaga mais o trabalho feito: fica um resumo com as falas, os comandos e os resultados, em vez de só as 6 últimas falas.
- "OpenAI — minha API" numa conversa que começou num modelo da conta: o raciocínio cifrado pela conta, que a API não aceita, fica de fora.
- "Usar este reset", "Configurar" e "Sair…" (menu da cota) e "Renomear" (pastas recentes) abriam uma janela invisível que travava os cliques; agora a pergunta aparece dentro do próprio menu.

## [1.5.1] - 2026-11-10 · compilação 20261111011834

### Corrigido
- Codex › Continuar pela API: o gasto final não aparece mais como US$ 0,00 quando o painel da OpenAI ainda não informou o custo. O painel mostra as requisições antes do custo e não atualiza o saldo na hora; agora o cartão diz que o custo ainda não foi informado, usa o custo do dia quando o saldo está parado e confere de novo 5, 15, 60 e 180 minutos depois do fim.

## [1.5.0] - 2026-11-10 · compilação 20261111005816

### Adicionado
- Codex › Continuar pela API (menu da cota): as conversas paradas por falta de cota continuam pela sua chave da API da OpenAI, na mesma conversa e com o mesmo modelo e nível, com gasto ao vivo e o botão Parar.
- Configurações › Modelos: o Claude no seletor do Codex pode executar comandos e editar arquivos (desligado por padrão); nas etapas longas, o Codex recebe o aviso de que ele ainda trabalha.

### Corrigido
- Com o Codex bloqueado pela conta, a cota mostra o motivo e quando volta, e a conversa parada não vira mais "Estado desconhecido".
- Fechar o componente das IAs no Codex encerra também o Claude Code e os comandos dele.
- A linha fina na base da barra não pisca mais sobre o Claude, o ChatGPT e o Edge maximizados: aparece sempre que há uma janela maximizada embaixo.

## [1.4.8] - 2026-11-10 · compilação 20261110135241

### Corrigido
- Memória: cada vez que Configurações era aberta e fechada, a janela continuava inteira na memória, cerca de 36 MB por vez, e ainda se atualizava a cada leitura das cotas do Gemini. O WinUI não libera janelas fechadas, então agora a mesma janela é reaproveitada: fechar só a esconde, e escondida ela não faz leituras. Medido: 4 aberturas deixavam 146 MB presos; agora a primeira custa cerca de 18 MB uma vez só, e as seguintes não acrescentam nada.
- Memória: os logotipos das IAs (Gemini, Copilot, OpenAI e outros) eram desenhados com 1898 × 1898 pixels, 14 MB cada, para aparecer com uns 20 pixels. Agora são desenhados no tamanho em que aparecem: só os ícones das cotas chegavam a ocupar 58 MB. No Gerenciador de Tarefas, a barra abre com cerca de 233 MB em vez de 253 MB.
- Área de transferência: a imagem de uma cópia de tela é liberada logo depois de convertida, em vez de esperar a próxima coleta de memória.

## [1.4.7] - 2026-11-10 · compilação 20261110094036

### Corrigido
- Memória: na 1.4.6, a devolução ao Windows da memória que o .NET reserva na abertura (1 minuto depois de abrir a barra) não acontecia, porque o temporizador dela era descartado antes de disparar; só a devolução ao apagar a tela funcionava. Agora as duas funcionam (medido logo depois de abrir: de 80 para 26 MB reservados).

## [1.4.6] - 2026-11-10 · compilação 20261110093029

### Corrigido
- Uso de CPU com a tela apagada ou a sessão bloqueada: a barra seguia trabalhando para ninguém. Lia os sensores a cada segundo, consultava as janelas do ChatGPT e do Claude, abria navegadores ocultos para ler cotas (a cada 5 a 6 minutos), fotografava a tela para o fundo adaptativo e animava o módulo do agente. Agora tudo isso para quando a tela da sessão apaga ou a sessão é bloqueada, e volta na hora em que a tela acende (medido com a tela apagada: de 3,9% para 0,5% de um núcleo).
- Uso de CPU enquanto uma IA trabalha: o brilho do contorno, a estrela do Claude, os logotipos girando e o círculo da tarefa agora andam num relógio único de cerca de 32 quadros por segundo. Antes, essas animações faziam a barra ser redesenhada na taxa da tela (165 vezes por segundo neste PC). O visual é o mesmo (medido com uma IA trabalhando: a barra de 15,6% para 4,5% de um núcleo, e o desenho da tela de 11,1% para 1,8%).
- Placa de vídeo: o uso e a temperatura agora vêm direto do kernel gráfico do Windows, a mesma fonte do Gerenciador de Tarefas. Antes, cada leitura do uso percorria cerca de 900 contadores (3 ms de CPU a cada 2 segundos), e a temperatura da NVIDIA vinha do nvidia-smi.exe, aberto a cada 10 segundos (44 ms de CPU por vez, e podia acordar a placa dedicada só para isso). Se a placa dedicada estiver desligada para economizar energia, a temperatura dela fica oculta até ela voltar a ser usada.
- Painel da CPU: o número de processos, threads e handles agora vem de uma chamada só do Windows. Os contadores usados antes percorriam todos os processos e threads do PC a cada segundo, gastando cerca de 1% de um núcleo só para mostrar três números.
- Etapas da tarefa: cada linha da conversa agora é interpretada uma vez só. Antes, a barra guardava na memória até 2 milhões de caracteres de cada conversa e interpretava tudo de novo a cada mudança, várias vezes por minuto enquanto a IA trabalha.
- Conversas no aplicativo do ChatGPT e do Claude: a janela do aplicativo é consultada a cada 2,5 segundos só quando ele está em uso ou tem uma conversa em andamento; fora disso, a cada 10 segundos. Cada consulta também faz o aplicativo consultado trabalhar (medido: o ChatGPT parado subia de 0,3% para 2,5% de um núcleo só por causa delas).
- IA local: com o Ollama fechado, a barra procura o servidor a cada 10 segundos, em vez de listar todos os processos do PC a cada 2 segundos.
- Temperatura pelo LibreHardwareMonitor ou pelo OpenHardwareMonitor: quando eles não estão instalados, a barra para de perguntar a cada 10 segundos (cada tentativa terminava em erro no serviço WMI).
- Memória: a barra devolve ao Windows a memória que o .NET reserva na abertura e quando a tela apaga (medido: de 100 para 21 MB reservados), e passa a usar o Segment Heap, o gerenciador de memória do Windows usado pelo Edge e pelo Chrome. No Gerenciador de Tarefas, a barra caiu de cerca de 356 para cerca de 260 MB.

## [1.4.5] - 2026-11-09 · compilação 20261110024050

### Corrigido
- Memória e disco com sessões longas do Claude Code ou do Codex: a cada mudança da conversa, a barra relia o arquivo inteiro da conversa (8,8 MB numa sessão longa, várias vezes por minuto) para acompanhar as etapas da tarefa. As linhas grandes se acumulavam na memória (cerca de 280 MB a mais) e o disco ficava sendo lido o tempo todo. Agora ela lê só o que foi acrescentado desde a última vez (medido: leitura de disco de 184 para 10 KB/s, e a barra em cerca de 350 MB em vez de 600 a 660 MB).
- Uso de CPU e placa de vídeo enquanto uma IA trabalha: o brilho colorido em volta do módulo do agente era refeito com desfoque a cada quadro da tela (165 vezes por segundo neste PC, nas duas barras) e chegava a ocupar de 18 a 35% de um núcleo e 8% da placa de vídeo. Agora o contorno desfocado é desenhado uma vez só e as cores passam por trás dele 30 vezes por segundo. O visual é o mesmo, com cerca de metade da CPU e da placa de vídeo (medido: de 17,9% para 8,3% de um núcleo e de 8,4% para 3,6% da placa).
- IA local: quando a placa de vídeo erra um cálculo (erro de CUDA como "illegal memory access" ou "misaligned address", comum com overclock acima do que a placa aguenta), a mensagem agora diz isso e sugere reduzir o overclock. Antes ela falava em falta de memória. Se o Ollama estiver reabrindo o modelo depois de cair, a barra pede para tentar de novo em alguns segundos, em vez de dizer que o serviço está instável e que "não é falha do seu PC".
- Modelos locais que pensam (como o Qwen 3.5) no Codex: o seletor mostrava só "Alto", sem escolha, porque o Codex não exibe o nível "sem raciocínio". Agora aparecem **Baixo** (sem raciocínio, mais rápido) e **Alto** (pensa antes de responder), e o Baixo de fato desliga o raciocínio. Os modelos já no seletor passam a ter os dois níveis na próxima verificação das IAs no Codex.

## [1.4.4] - 2026-11-09 · compilação 20261110010828

### Corrigido
- Uso de memória: com tudo ligado, a barra ocupava cerca de 1,7 GB, dos quais 1,3 GB eram navegadores WebView2 ocultos abertos o tempo todo (no Gerenciador de Tarefas eles aparecem como "Microsoft Edge"). Agora esses navegadores abrem só quando são usados, e a barra fica em cerca de 350 MB entre uma leitura e outra.
  - Cotas do Gemini, créditos da Microsoft e painel da OpenAI: o navegador abre para cada leitura (alguns segundos, no intervalo das cotas) e fecha em seguida. O login continua gravado. Com o menu de cotas aberto, as cotas do Gemini continuam atualizando a cada 2 segundos.
  - Fechar a janela do painel da OpenAI agora fecha de verdade, em vez de só escondê-la.
  - Conversas com o Copilot e o Gemini pelo site: a página fecha depois de 15 minutos sem uso. A próxima pergunta abre outra, com o mesmo login e com o histórico da conversa da barra.

## [1.4.3] - 2026-11-09 · compilação 20261109201912

### Corrigido
- Fechar a barra (menu da bandeja, atualização, desinstalação ou `tools\stop-bar.ps1`) às vezes não encerrava o programa: a barra sumia da tela, mas o WinStatusBar continuava rodando escondido, sem os serviços, até ser encerrado à força (na atualização, o instalador fazia isso).
  - Causa: o WinUI só termina quando a última janela do programa fecha. As leituras de cotas do Gemini e de créditos da Microsoft usam janelas ocultas do WebView2, e os timers delas continuavam ativos depois do pedido de saída e recriavam essas janelas. A última janela nunca fechava.
  - Agora esses timers param no início da saída, e o programa termina sozinho logo depois de remover a barra, o ícone da bandeja e a ponte do Codex, sem esperar o WinUI se desmontar. Antes, esse desmonte às vezes derrubava o programa com uma IA respondendo, e o relatório de erros do Windows segurava a saída por 10 a 25 segundos.
  - Limite de segurança: se a saída não terminar em 3 segundos (por exemplo, com a barra ocupada), a própria barra libera o espaço reservado no topo da tela e se encerra. O registro (`winstatusbar.log`) diz em que etapa ela estava.

## [1.4.2] - 2026-11-09 · compilação 20261109163414

### Alterado
- IAs da barra no Codex: a ligação automática acontece só onde a barra já estava instalada (na atualização, se o PC tem o Codex e a ligação nunca foi feita). Numa instalação nova, a ligação fica desligada até você clicar em "Ligar no Codex", em Configurações › Modelos.

## [1.4.1] - 2026-11-09 · compilação 20261109103623

### Corrigido
- Atualização automática: uma queda de conexão no meio do download mostra "A conexão com o GitHub caiu durante o download", em vez de um texto técnico em inglês.
- Atualização automática: o instalador já baixado e conferido é reaproveitado. Depois de 3 falhas seguidas da mesma versão, a consulta automática passa a esperar 6 horas (o botão "Verificar atualizações" continua tentando na hora). Antes, uma falha que se repetia baixava cerca de 270 MB a cada 15 minutos.
- Redes com proxy que pede o login do Windows: a atualização e o download do Microsoft Edge WebView2 passam a enviar as credenciais da conta.
- Instalador: quando a instalação falha, a etapa 3 explica o motivo em português simples (acesso negado, arquivo em uso, disco cheio) e só diz "Nada foi alterado" quando os arquivos antigos ainda estavam no lugar.

### Alterado
- Publicação: a busca de segredos confere também os commits ainda não enviados e os nomes internos, e uma versão já publicada é recusada antes de qualquer mudança.

## [1.4.0] - 2026-11-09 · compilação 20261109093522

### Adicionado
- Instalador com assistente de 3 etapas (Sobre → Instalando → Concluído) para quem abre o arquivo com dois cliques. As atualizações automáticas continuam sem nenhuma janela.
- Configurações › Atualizações (aba nova): versão instalada, botão "Verificar atualizações" com o andamento (procurando, baixando, instalando ou o motivo de uma falha) e o que mudou em cada versão.
- Instalação pelo winget, sem o aviso do SmartScreen: `winget install winstatusbar` (depois que a Microsoft aprovar o pacote).

### Alterado
- Atualizações automáticas pelas Releases do GitHub (smendesjunior/WinStatusBar), a cada 15 minutos, em silêncio e sem pedir administrador. O instalador baixado é conferido (tamanho e SHA-256) antes de rodar.
- Esta é a última versão distribuída pelo compartilhamento de rede e pela pasta do OneDrive. Os PCs que a recebem por lá passam a se atualizar pelo GitHub.
- Sobre: a linha de atualizações foi para a aba Atualizações.
- Aplicativos instalados: editor "Sidney Junior" e link para a página do projeto.

## [1.3.2] - 2026-11-09 · compilação 20261109050307

### Corrigido
- Tarefas do Codex: uma execução do `codex exec` cujo processo terminou sem gravar o fim (ex.: um teste do seletor de modelos que ficou sem resposta) deixa de aparecer como "Executando" para sempre. Depois de 2 minutos em silêncio, se não houver nenhum `codex exec` aberto que possa ser o dono dela, a barra mostra "Execução interrompida".
- Menu "Tarefa exibida na barra": parou de piscar com o menu aberto, principalmente com o mouse em cima. Antes, cada atualização (como o Claude Code mudando de etapa) recriava todas as linhas; agora só o conteúdo da linha que mudou é trocado.

## [1.3.1] - 2026-11-08 · compilação 20261109003617

### Corrigido
- Gemini e Microsoft Copilot (na barra e nas IAs do Codex): as páginas escondidas deixam de ser desaceleradas pelo navegador interno quando ficam fora da tela, e as respostas chegam mais rápido (ex.: Gemini 3.6 Flash, de 13 s para cerca de 9 s). A demora do modo "3.1 Pro" vem do próprio Gemini na conta usada pela barra.
- IAs no Codex: quando uma resposta do Gemini ou do Copilot passa de 40 s, uma foto e o estado da página ficam em `%LOCALAPPDATA%\WinStatusBar\codex-ias` (lenta-gemini.png e .json), para diagnóstico.
- IAs no Codex: um erro inesperado do encaminhador vai só para o registro, sem abrir janela de erro.
- IAs no Codex: religar ou "Corrigir problemas" sem mudança no config.toml não cria mais uma cópia de segurança a cada vez (a cópia sai só quando o arquivo muda).

### Alterado
- Caixa de mensagem do chat: o texto de exemplo mostra o que dá para pedir ("Pergunte o que quiser ou peça algo, como renomear arquivos de uma pasta").

## [1.3.0] - 2026-11-08 · compilação 20261109001225

### Adicionado
- Configurações › Modelos (aba nova):
  - "Verificar e atualizar modelos": relê, só quando você clica, os modelos de cada IA configurada e atualiza de uma vez as listas do chat da barra e o seletor de modelos do Codex. Mostra a lista das IAs detectadas no PC, cada uma com o seu estado (NO CODEX, FORA e o motivo, FALHA com "Tentar de novo", "Entrar" quando falta login) e o que entrou ou saiu.
  - Ligação com o Codex com selo de estado (ONLINE, FALHA, DESLIGADO, INDISPONÍVEL), "Ligar no Codex", "Desligar (desfazer)" e "Corrigir ligação".
  - Modelos da OpenAI possivelmente obsoletos são apontados e só saem do Codex com a sua confirmação.
- IAs da barra no seletor de modelos do Codex, dentro do pacote da barra. Substitui o app avulso "Codex IAs" e o encaminhador em Python.
  - Encaminhador próprio na porta 11435, só para o próprio PC. Continua funcionando com a barra fechada e inicia com o Windows.
  - Só entram as IAs configuradas no PC: Claude Code com conta, Gemini e Copilot com login na barra (com os modos dos sites), Lenovo Qira com a ponte local, APIs com chave na barra e modelos locais.
  - Os modelos da OpenAI continuam iguais, pela conta. Se o Codex já usava o Ollama, os pedidos continuam passando por ele.
  - Opções "OpenAI — minha API" pela chave da API.
  - Modelos novos do Ollama entram no seletor do Codex na verificação, e os apagados saem.
  - Na primeira vez que esta versão roda num PC com o Codex, a ligação é feita sozinha, com cópia de segurança do config.toml. Quem desligar depois continua desligado.
- "Corrigir problemas das IAs" (menu "…" da barra e Configurações › Modelos): confere e conserta sozinho o que as IAs da barra e do Codex precisam:
  - o encaminhador parado ou travado, ou a porta ocupada pelo encaminhador antigo;
  - o config.toml alterado por outro programa, as IAs fora do seletor e o início com o Windows;
  - a ponte antiga da barra, o Ollama parado e o Lenovo Qira travado ou sem o serviço de modelos;
  - a ligação do Claude Code com a barra e as integrações da barra.
  No fim, verifica os modelos. O que depende de você (login, ponte do Qira com administrador) aparece com o botão certo. "Refazer todas as ligações" refaz tudo mesmo sem erro detectado.
- Gemini e Copilot no chat da barra: os modos do seletor de cada site (ex.: "Pro", "Think Deeper", submenu "GPT") aparecem na lista e são escolhidos no site antes do envio.

### Alterado
- Claude: a lista de modelos vem do próprio Claude Code e é a mesma para a barra e o Codex; muda só na verificação.
- Modelos da OpenAI pela API: os níveis de pensamento vêm da lista do Codex instalado, atualizada na verificação.
- A lista "Codex" do chat da barra não mostra mais as IAs da própria barra que estão no seletor do Codex.
- Instalador:
  - na atualização, encerra o encaminhador do Codex antes de trocar os arquivos (a barra o inicia de novo);
  - na desinstalação, devolve o config.toml do Codex de antes.

### Corrigido
- Lenovo Qira:
  - logo depois de um reinício do Qira, a barra dizia que não tinha acesso; agora espera a ponte local por até 45 s e diz se ela está ativa;
  - o reinício do Qira não é mais interrompido no meio quando a pergunta é cancelada.

## [1.2.1] - 2026-11-08 · compilação 20261108215409

### Corrigido
- Lenovo Qira: parar a pergunta enquanto ela espera a vez do Codex IAs mostrava "ocupado por mais de 5 minutos"; agora mostra "Interrompido", como nos demais casos.

## [1.2.0] - 2026-11-08 · compilação 20261108213933

### Alterado
- Lenovo Qira compartilhado com o Codex IAs (`Aplicativos IA\Codex IAs`), o app que leva Claude, Gemini, Copilot e Qira ao seletor de modelos do Codex sem depender da barra:
  - uma pergunta por vez entre a barra e o Codex IAs: se o Codex estiver usando o Qira, a barra mostra "aguardando a vez" e envia logo depois;
  - a leitura dos créditos e a conferência antecipada do Qira ficam para depois quando o Codex IAs está usando o Qira;
  - o reinício completo do Qira (quando o núcleo trava) respeita o intervalo de 10 minutos contando também os reinícios feitos pelo Codex IAs.
- Sem o Codex IAs instalado, nada muda.

## [1.1.0] - 2026-11-08 · compilação 20261108210420

### Adicionado
- Fundo adaptativo: com uma janela na metade da tela, ou duas lado a lado encostadas no topo, a barra fica na cor sólida do tema do Windows.
- Fundo adaptativo, barra transparente: cada parte da barra escolhe texto e ícones claros ou escuros pelo papel de parede logo atrás dela, pelo critério de contraste de acessibilidade (WCAG).
  - Os botões com fundo próprio (a pílula do agente e "Pergunte à sua IA") continuam no tema do Windows.

### Alterado
- Fundo adaptativo: Mica, Mica Alt ou Acrílico acompanham o estado ativo ou inativo da janela sem serem recriados.
  - A transição é a mesma do Windows.
  - As cores sólidas entram por cima com transição suave.
  - A troca da base acontece coberta, sem quadro vazio, e a barra não pisca mais.
- Fundo adaptativo mais leve:
  - a leitura roda fora da thread da interface, com uma captura de tela por leitura;
  - o nome do processo só é buscado ao gravar o log;
  - ao arrastar janelas, há no máximo uma leitura a cada 100 ms;
  - eventos de outros monitores são ignorados;
  - a verificação de segurança passa de 1 s para 3 s quando nada muda.
- Fundo, texto e ícones acompanham em tempo real as trocas de janela e o papel de parede:
  - ao minimizar, restaurar, mostrar a área de trabalho ou trocar de janela, a barra lê em rajada, a cada 80 ms, durante a animação do Windows;
  - quando o papel de parede muda, a leitura é imediata;
  - com a barra transparente, a conferência roda a cada 1 s.
- Troca imediata ao voltar para uma janela já vista, porque a aparência dela fica memorizada.
  - Trocar entre material e cor sólida exige duas leituras concordando.
- Traduções:
  - 392 textos novos em inglês, espanhol, francês, japonês e chinês;
  - 133 traduções automáticas antigas corrigidas. "Cotas do Claude" aparecia como "ações do Claude", "Codex" como "Códice" e "法典", e "Mica Alt" como "Alt Mica".

### Corrigido
- Uma janela pequena na frente da barra de título (miniplayer, notificação, diálogo) contaminava a cor da barra.
- Com "Mostrar cor de destaque nas barras de título" ligada, a barra podia mostrar Mica em vez da cor de destaque.
- Uma janela no tamanho normal quase do tamanho da tela, encostada no topo, agora é tratada como maximizada.
- Mensagens do Copilot, do Gemini e do Qira agora aparecem no idioma do app.

## [1.0.0] - até 2026-11-08 · compilações até 20261108200604

A versão inicial cobre todas as compilações entregues até 08/11/2026. As últimas trouxeram:
- troca de IA, modelo e nível no meio da conversa sem perder o contexto, com a linha "IA alterada de … para …", como no Codex;
- erros de todas as IAs explicados em português, com o detalhe técnico à parte;
- IA local com modelo só de texto (por exemplo, phi4-mini): a captura da janela vai como texto reconhecido pelo OCR do Windows, o que corrigiu o "HTTP 400";
- lista de modelos da IA local relida do Ollama a cada abertura do menu.
