# supabase/functions/Dockerfile
FROM denoland/deno:1.46.3

WORKDIR /app

COPY . .

RUN deno cache --reload index.ts

CMD ["deno", "run", "--allow-net", "--allow-env", "index.ts"]