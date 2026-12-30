"""Ponte exclusiva do contêiner Moto sem rede. stdout é o protocolo com o teste .NET."""
import json
import os
import re
import socket
import sys
import time
from collections import Counter


def check(ok, reason):
    if not ok:
        raise RuntimeError(reason)


project, kind = sys.argv[1:]
endpoint = "http://127.0.0.1:5000"
check(re.fullmatch(r"lam11-[0-9a-f]{32}", project) and project == os.getenv("LAM11_PROJECT"),
      "Identidade do laboratório inválida")
check(kind in ("users", "payments"), "Fila inválida")
check({name for _, name in socket.if_nameindex()} == {"lo"}, "Rede externa detectada")
required = {
    "AWS_ENDPOINT_URL": endpoint, "AWS_ENDPOINT_URL_SQS": endpoint,
    "AWS_ACCESS_KEY_ID": "testing", "AWS_SECRET_ACCESS_KEY": "testing",
    "AWS_EC2_METADATA_DISABLED": "true", "AWS_CONFIG_FILE": "/dev/null",
    "AWS_SHARED_CREDENTIALS_FILE": "/dev/null",
}
check(all(os.getenv(k) == v for k, v in required.items()), "Ambiente inválido")
check(not any(os.getenv(k) for k in ("AWS_PROFILE", "AWS_DEFAULT_PROFILE", "AWS_SESSION_TOKEN",
                                     "AWS_WEB_IDENTITY_TOKEN_FILE", "AWS_CONTAINER_CREDENTIALS_FULL_URI")),
      "Credencial externa detectada")

import boto3
from botocore.config import Config

sqs = boto3.client("sqs", region_name="us-east-1", endpoint_url=endpoint,
                   aws_access_key_id="testing", aws_secret_access_key="testing",
                   config=Config(proxies={}, connect_timeout=2, read_timeout=5, retries={"max_attempts": 0}))
name = f"{project}-{kind}"
base = endpoint + "/123456789012/"
prefix = "arn:aws:sqs:us-east-1:123456789012:"
source, dead = base + name, base + name + "-dlq"
policy = {"deadLetterTargetArn": prefix + name + "-dlq", "maxReceiveCount": 5}


def attrs(url):
    return sqs.get_queue_attributes(QueueUrl=url, AttributeNames=["All"])["Attributes"]


def create(queue, retention, redrive=None):
    settings = {"VisibilityTimeout": "3", "MessageRetentionPeriod": retention}
    if redrive:
        settings["RedrivePolicy"] = json.dumps(redrive)
    url = sqs.create_queue(QueueName=queue, Attributes=settings)["QueueUrl"]
    check(url == base + queue, "URL inesperada")
    actual = attrs(url)
    check(actual["QueueArn"] == prefix + queue and actual["VisibilityTimeout"] == "3" and
          actual["MessageRetentionPeriod"] == retention, "Atributos divergentes")
    if redrive:
        saved = json.loads(actual["RedrivePolicy"])
        check(saved["deadLetterTargetArn"] == redrive["deadLetterTargetArn"] and
              int(saved["maxReceiveCount"]) == 5, "Redrive divergente")


def receive(url):
    return sqs.receive_message(QueueUrl=url, MaxNumberOfMessages=10,
                               AttributeNames=["ApproximateReceiveCount"]).get("Messages", [])


def counts(url):
    data = attrs(url)
    return tuple(int(data[key]) for key in ("ApproximateNumberOfMessages",
                 "ApproximateNumberOfMessagesNotVisible", "ApproximateNumberOfMessagesDelayed"))


def acknowledge(batch, response, expected):
    check(set(response) == {"batchItemFailures"} and isinstance(response["batchItemFailures"], list),
          "Resposta parcial inválida")
    failed = [item["itemIdentifier"] for item in response["batchItemFailures"]]
    check(len(failed) == len(set(failed)) and set(failed) == expected, "Confirmação insegura")
    for message in batch:
        if message["MessageId"] not in expected:
            sqs.delete_message(QueueUrl=source, ReceiptHandle=message["ReceiptHandle"])


def run():
    for _ in range(30):
        try:
            with socket.create_connection(("127.0.0.1", 5000), timeout=1):
                break
        except OSError:
            time.sleep(0.25)
    check(not sqs.list_queues(QueueNamePrefix=name).get("QueueUrls"), "Use um laboratório novo")
    create(name + "-dlq", "1209600")
    create(name, "345600", policy)
    cases = json.loads(input())
    pending = {}
    for label, body in cases.items():
        mid = sqs.send_message(QueueUrl=source, MessageBody=body)["MessageId"]
        pending[mid] = label
    check(len(pending) == len(cases), "IDs repetidos")
    for attempt in range(1, 6):
        batch = receive(source)
        check(Counter(m["MessageId"] for m in batch) == Counter(pending.keys()), "Reentrega divergente")
        check(all(int(m["Attributes"]["ApproximateReceiveCount"]) == attempt and
                  m["Body"] == cases[pending[m["MessageId"]]] for m in batch), "Tentativa inválida")
        check(counts(dead) == (0, 0, 0), "Redrive prematuro")
        print(json.dumps({"Records": [
            {"messageId": m["MessageId"], "body": m["Body"], "receiptHandle": m["ReceiptHandle"],
             "attributes": m["Attributes"], "eventSourceARN": prefix + name,
             "eventSource": "aws:sqs", "awsRegion": "us-east-1"} for m in batch]}), flush=True)
        pending = {mid: label for mid, label in pending.items()
                   if label not in ("user", "approved", "rejected") and
                   not (label == "transient" and attempt >= 2)}
        acknowledge(batch, json.loads(input()), set(pending))
        time.sleep(3.2)

    # O sexto poll dispara a avaliação de redrive do Moto. Nunca enviar diretamente à DLQ.
    check(not receive(source) and counts(source) == (0, 0, 0), "Fila principal não esvaziou")
    check(counts(dead) == (len(pending), 0, 0), "Total de redrive incorreto")
    check(Counter(m["Body"] for m in receive(dead)) == Counter(cases[k] for k in pending.values()),
          "Corpos divergentes na DLQ")
    with open(f"/tmp/lam11-{kind}.ok", "x", encoding="ascii") as proof:
        proof.write(name)
    print(f"MOTO {kind} DLQ={len(pending)} source=0", flush=True)


run()
