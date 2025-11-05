import { serve } from "https://deno.land/std/http/server.ts";

const RABBITMQ_USER = Deno.env.get("RABBITMQ_USER")!;
const RABBITMQ_PASS = Deno.env.get("RABBITMQ_PASS")!;
const RABBITMQ_HOST = Deno.env.get("RABBITMQ_HOST")!;
const QUEUE_NAME = "task_queue";

serve(async (req) => {
  const body = await req.json();

  const message = {
    routing_key: QUEUE_NAME,
    payload: JSON.stringify({
      task_id: body.id,
      code: body.code,
      language: body.language,
    }),
    payload_encoding: "string",
  };

  const auth = btoa(`${RABBITMQ_USER}:${RABBITMQ_PASS}`);

  const response = await fetch(`http://${RABBITMQ_HOST}:15672/api/exchanges/%2F/amq.default/publish`, {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      "Authorization": `Basic ${auth}`,
    },
    body: JSON.stringify(message),
  });

  if (!response.ok) {
    return new Response(`Failed to publish message: ${response.statusText}`, { status: 500 });
  }

  return new Response("Message sent to RabbitMQ", { status: 200 });
});
