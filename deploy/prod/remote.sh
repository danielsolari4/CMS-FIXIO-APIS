#!/usr/bin/env bash
# Parte del despliegue que corre en el servidor. La manda deploy.sh por ssh: no ejecutarla suelta.
# Todo va dentro de funciones y se llama al final, para que bash lea el archivo entero antes de empezar.

morir() { echo; echo "NO SE DESPLEGÓ: $*" >&2; exit 1; }
anotar() { echo "$(date -u +%FT%TZ) $*" >> releases/deploys.log; }

ip_de() { docker inspect -f '{{with index .NetworkSettings.Networks "rino-net"}}{{.IPAddress}}{{end}}' "$1"; }

# Código HTTP de una ruta pedida directo al contenedor, como la pediría nginx.
estado() {
  curl -s -o /dev/null -m 30 -w '%{http_code}' -H "Host: $2" -H 'X-Forwarded-Proto: https' "http://$(ip_de "$1")$3" || true
}

esperar() {
  for _ in $(seq 1 60); do
    [ "$(estado "$1" "$2" /)" != 000 ] && return 0
    sleep 1
  done
  return 1
}

# Pedidos reales que ese sitio respondió bien en la última media hora.
rutas_de() {
  docker logs --since 30m nginx 2>/dev/null | grep -F "\"$1\" \"GET " | grep '" 200 ' |
    sed -E 's/.*"GET ([^ ]+) HTTP.*/\1/' | grep -vE '\.(js|css|png|jpe?g|svg|woff2?|ico|map)(\?|$)' |
    grep -viE 'logout|logoff|signout|purge|sync|rebuild|delete|remove|send|reset|confirm|publish|generate' | sort -u | head -10
  echo /
}

# Guarda cómo responde hoy la versión publicada, para comparar la nueva contra eso.
medir() {
  local contenedor=$1 host=$2 archivo=$3 ruta
  : > "$archivo"
  while IFS= read -r ruta; do
    echo "$(estado "$contenedor" "$host" "$ruta") $ruta" >> "$archivo"
  done < <(rutas_de "$host" || true)
}

comparar() {
  local contenedor=$1 host=$2 archivo=$3 antes ruta ahora fallas=0 total=0
  while read -r antes ruta; do
    ahora=$(estado "$contenedor" "$host" "$ruta")
    total=$((total + 1))
    if { { [ "$ahora" = 000 ] || [ "$ahora" -ge 500 ]; } && [ "$antes" -lt 500 ]; } || { [ "$antes" = 200 ] && [ "$ahora" != 200 ]; }; then
      echo "  FALLA ${ruta%%\?*}: antes $antes, ahora $ahora"
      fallas=$((fallas + 1))
    fi
  done < "$archivo"

  # El admin: que estén todos los archivos que pide la aplicación nueva.
  local recurso
  while IFS= read -r recurso; do
    ahora=$(estado "$contenedor" "$host" "$recurso")
    total=$((total + 1))
    if [ "$ahora" = 404 ] || [ "$ahora" = 000 ] || [ "$ahora" -ge 500 ]; then
      echo "  FALLA $recurso: $ahora"
      fallas=$((fallas + 1))
    fi
  done < <(docker exec "$contenedor" cat /app/wwwroot/app/index.html 2>/dev/null | grep -oE '/app/assets/[^"]+' || true)

  [ "$fallas" = 0 ] && echo "  pruebas OK ($total pedidos)"
}

compilar() {
  local servicio=$1 dockerfile=$2 nuevo=$3 quien=$4
  cp "$REL/source/$dockerfile" "$REL/Dockerfile.$servicio"
  # Los archivos de la aplicación anterior siguen disponibles para quien tenga el admin abierto mientras se publica.
  if docker exec "$servicio" test -d /app/wwwroot/app/assets 2>/dev/null; then
    docker cp "$servicio:/app/wwwroot/app/assets" "$REL/source/previous-assets"
    printf '\nCOPY previous-assets/ /tmp/previous-assets/\nRUN cp -rn /tmp/previous-assets/. /app/wwwroot/app/assets/ || true\n' >> "$REL/Dockerfile.$servicio"
  fi
  echo "Compilando $servicio..."
  docker build -f "$REL/Dockerfile.$servicio" --label "rino.commit=$nuevo" --label "rino.by=$quien" \
    -t "rino/$servicio:c-${nuevo:0:7}" "$REL/source" > "$REL/build-$servicio.log" 2>&1 ||
    { tail -30 "$REL/build-$servicio.log"; morir "falló la compilación de $servicio; producción no se tocó"; }
}

# Levanta la versión nueva aparte, con la misma configuración, sin recibir tráfico.
probar_aparte() {
  local servicio=$1 host=$2 imagen=$3
  printf 'services:\n  %s:\n    image: %s\n' "$servicio" "$imagen" > "$REL/prueba-$servicio.yml"
  docker rm -f "$servicio-candidate" >/dev/null 2>&1 || true
  CANDIDATOS+=("$servicio-candidate")
  docker compose -f compose.yml -f "$REL/prueba-$servicio.yml" run -d --no-deps --name "$servicio-candidate" "$servicio" >/dev/null
  echo "Probando $servicio aparte, sin tráfico..."
  esperar "$servicio-candidate" "$host" && comparar "$servicio-candidate" "$host" "$REL/antes-$servicio.txt" ||
    morir "la versión nueva de $servicio no pasa las pruebas; producción no se tocó"
  docker rm -f "$servicio-candidate" >/dev/null
}

publicar_servicio() {
  local servicio=$1 host=$2 imagen=$3 nuevo=$4 quien=$5 anterior
  anterior=$(docker inspect "$servicio" -f '{{.Image}}')
  echo "Publicando $servicio..."
  docker tag "$anterior" "rino/$servicio:rollback"
  docker tag "$imagen" "rino/$servicio:prod"
  docker compose up -d --no-deps "$servicio"
  if ! { esperar "$servicio" "$host" && comparar "$servicio" "$host" "$REL/antes-$servicio.txt"; }; then
    echo "Falló en producción: vuelvo $servicio a la versión anterior."
    docker tag "$anterior" "rino/$servicio:prod"
    docker compose up -d --no-deps "$servicio"
    anotar "$quien $servicio ${nuevo:0:7} FALLÓ y se volvió atrás"
    morir "la versión nueva de $servicio falló al publicarla"
  fi
  anotar "$quien $servicio ${nuevo:0:7}"
}

vigilar() {
  sleep 60
  local host log
  log="$(docker logs --since 60s nginx 2>/dev/null)"
  for host in "$@"; do
    local suyos
    suyos="$(grep -F "\"$host\" " <<< "$log" || true)"
    echo "  $host, últimos 60 s: $(grep -c . <<< "$suyos") pedidos, $(grep -c '" 502 ' <<< "$suyos") con 502, $(grep -c '" 500 ' <<< "$suyos") con 500"
  done
}

principal() {
  set -euo pipefail
  cd /opt/rino
  local accion=$1 app=$2 quien=$3
  shift 3

  # Un solo despliegue a la vez en todo el servidor, aunque lo lancen desde dos computadoras.
  exec 9> releases/deploy.lock
  flock -n 9 || morir "hay otro despliegue en curso; esperá a que termine"

  local spec servicio dockerfile host actual copia
  if [ "$accion" = volver ]; then
    IFS='|' read -r servicio host <<< "$1"
    docker image inspect "rino/$servicio:rollback" >/dev/null 2>&1 || morir "no hay versión anterior guardada de $servicio"
    docker tag "$(docker inspect "$servicio" -f '{{.Image}}')" "rino/$servicio:descartada"
    docker tag "rino/$servicio:rollback" "rino/$servicio:prod"
    docker compose up -d --no-deps "$servicio"
    esperar "$servicio" "$host" || echo "REVISAR: $servicio no responde"
    anotar "$quien $servicio VOLVIÓ a la versión anterior"
    echo "Listo. Revertí el commit en git antes del próximo despliegue."
    return
  fi

  local nuevo=$1
  shift
  for spec in "$@"; do
    IFS='|' read -r servicio dockerfile host actual copia <<< "$spec"
    [ "$(docker inspect "$servicio" -f '{{.Image}}')" = "$actual" ] || morir "alguien publicó otra versión de $servicio mientras preparabas esta; volvé a correr el plan"
  done

  REL="releases/$app-$(date -u +%Y%m%d-%H%M%S)-${nuevo:0:7}"
  mkdir -m 700 "$REL"
  git clone --quiet --no-checkout "git/$app.git" "$REL/source"
  git -C "$REL/source" checkout --quiet --detach "$nuevo"

  # Primero se compila y se prueba todo; recién después se publica.
  CANDIDATOS=()
  trap '[ "${#CANDIDATOS[@]}" = 0 ] || docker rm -f "${CANDIDATOS[@]}" >/dev/null 2>&1 || true' EXIT
  for spec in "$@"; do
    IFS='|' read -r servicio dockerfile host actual copia <<< "$spec"
    compilar "$servicio" "$dockerfile" "$nuevo" "$quien"
    medir "$servicio" "$host" "$REL/antes-$servicio.txt"
  done
  for spec in "$@"; do
    IFS='|' read -r servicio dockerfile host actual copia <<< "$spec"
    if [ "$copia" = 1 ]; then
      probar_aparte "$servicio" "$host" "rino/$servicio:c-${nuevo:0:7}"
    else
      echo "$servicio no se prueba aparte (tiene tareas sobre la base real): se comprueba al publicar."
    fi
  done
  if [ "$accion" = probar ]; then
    echo "Probado. NO se publicó."
    return
  fi

  local hosts=()
  for spec in "$@"; do
    IFS='|' read -r servicio dockerfile host actual copia <<< "$spec"
    publicar_servicio "$servicio" "$host" "rino/$servicio:c-${nuevo:0:7}" "$nuevo" "$quien"
    hosts+=("$host")
  done
  echo "Publicado. Vigilando 60 segundos..."
  vigilar "${hosts[@]}"
}

principal "$@"
exit
