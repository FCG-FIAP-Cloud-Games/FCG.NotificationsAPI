# Notifications serverless na AWS

## Fluxo

`aws/template.yaml` provisiona um tópico SNS e uma fila SQS para cada tipo de evento,
uma DLQ por fila e uma função Lambda que processa lotes com `ReportBatchItemFailures`.
Cada registro é processado isoladamente; falha de um registro não solicita a repetição
dos demais. A Inbox e a intenção de notificação são confirmadas na mesma transação
PostgreSQL, usando as chaves `EventId + ConsumerName` já existentes.

Uma segunda invocação Lambda, agendada a cada minuto, executa o dispatcher persistente.
Ela recupera leases expirados e retenta apenas falhas conhecidas dentro de
`MaxAttempts`. O processamento SQS não envia e-mail diretamente: se a execução cair
após persistir a Inbox, a notificação continua pendente e será encontrada pelo
dispatcher agendado.

O handler Lambda e seus testes usam .NET 10 (`dotnet10`); as bibliotecas existentes da
API continuam em .NET 8. A runtime `dotnet10` foi escolhida para a nova implantação,
em vez da runtime .NET 8 próxima/ultrapassada da janela de depreciação AWS.
Consulte o [ciclo oficial das runtimes Lambda](https://docs.aws.amazon.com/lambda/latest/dg/lambda-runtimes.html)
antes de implantar e atualize a runtime conforme o calendário AWS.

## Implantação

Pré-requisitos: AWS SAM CLI, Docker para o build do SAM, PostgreSQL alcançável pela
VPC, sub-redes privadas e security groups, e um relay SMTP alcançável a partir da VPC.
A template cria os tópicos SNS; configure UsersAPI e PaymentsAPI para publicar nos
ARNs de saída, concedendo `sns:Publish` somente nesses tópicos. Aplique as migrations
do PostgreSQL no processo de implantação antes de ativar os mapeamentos de eventos;
as funções Lambda não executam migrations no startup.

```powershell
sam validate --template-file aws/template.yaml
sam build --template-file aws/template.yaml
sam deploy --guided --template-file aws/template.yaml
```

Forneça a connection string PostgreSQL e os parâmetros SMTP por mecanismo seguro de
implantação. `NoEcho` reduz exposição no terminal/stack, mas a configuração Lambda
continua acessível a principals com permissão para ler configuração da função;
em produção, prefira Secrets Manager com política IAM de menor privilégio. A VPC
precisa permitir conexões ao PostgreSQL e ao relay; para SES SMTP em endpoint público,
é necessário NAT ou um caminho de rede equivalente.

As filas têm retenção de 14 dias nas DLQs, movem a mensagem após cinco recepções e
usam visibilidade de 360 segundos para timeout SQS Lambda de 60 segundos. Os alarmes
CloudWatch disparam quando há mensagens visíveis em qualquer DLQ. Os grupos de log
retêm registros por 30 dias. A função agendada tem timeout de 15 minutos para acomodar
lotes de entrega; limite o `BatchSize` conforme a duração e o volume reais. Os alarmes
ficam visíveis no CloudWatch, mas não incluem ação de notificação; associe-os ao SNS ou
ao sistema de incidentes do ambiente.

## Ensaios independentes

Os processadores SQS são substituíveis nos testes: eventos artificiais e processadores
simulados cobrem SNS envelopado/raw, falhas parciais, concorrência e redelivery sem
UsersAPI ou PaymentsAPI. Os testes com PostgreSQL descartável existentes validam a
reserva concorrente da Inbox, transações, persistência após reinício, disputa entre
dispatchers e recuperação de estados `Preparing`/`Sending`.

Em um ambiente AWS isolado, publicar mensagens artificiais nos tópicos, enviar payload
inválido repetidamente, verificar a resposta parcial da Lambda e a chegada à DLQ,
republicar um `EventId` válido, reiniciar a função e confirmar uma única linha Inbox e
uma única intenção por destino. Limpe as filas de teste apenas após guardar evidência
do ensaio; não use dados de produção.

## Entrega e SES

A implementação atual mantém a abstração de entrega existente e usa SMTP persistente.
O endpoint SMTP do SES pode ser configurado como destino sem dependência AWS no código;
use credenciais SMTP do SES (não credenciais IAM), identidade de remetente verificada,
região correta e solicite saída do sandbox para entrega externa. Limites de envio e
reputação são por região/conta.

O SES SMTP confirma aceitação pelo relay, não entrega na caixa postal. Timeout ou
queda após o início do envio é tratado como `Unknown` e não reenviado automaticamente,
pois a aceitação externa pode ser incerta. Esse comportamento evita duplicidade em
troca de possível atraso/perda e exige reconciliação operacional. Uma integração SES
via API pode fornecer metadados de resposta mais ricos, mas não elimina a incerteza
entre aceitação do provedor e persistência local; portanto, não habilita reenvio seguro
por si só.
