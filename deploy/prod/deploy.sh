#!/usr/bin/env bash
# Despliegue a producción de los servicios de este repo. Qué servicios son: deploy/prod/config.sh
# Reglas y uso: el skill de .claude/skills/. El mismo script está en el repo del admin y en el de las APIs.
#
#   bash deploy/prod/deploy.sh                 muestra el plan, no toca nada
#   bash deploy/prod/deploy.sh --probar        compila y prueba en el servidor, no publica
#   bash deploy/prod/deploy.sh --publicar      compila, prueba y publica lo que cambió
#   bash deploy/prod/deploy.sh --volver --publicar --servicio <nombre>   vuelve ese servicio a la versión anterior
#
#   --desde <servicio>=<commit>   indica qué hay publicado, si no salió de este script
set -euo pipefail

HOST="${RINO_SSH:-rino-prod}"
MODO=plan CONFIRMADO=0 SERVICIO=""
declare -A DESDE=()
while [ $# -gt 0 ]; do
  case "$1" in
    --probar) MODO=probar ;;
    --publicar) CONFIRMADO=1; [ "$MODO" = volver ] || MODO=publicar ;;
    --volver) MODO=volver ;;
    --servicio) SERVICIO="$2"; shift ;;
    --desde) DESDE["${2%%=*}"]="${2#*=}"; shift ;;
    *) echo "Opción desconocida: $1" >&2; exit 64 ;;
  esac
  shift
done

morir() { echo; echo "NO SE DESPLEGÓ: $*" >&2; exit 1; }

cd "$(git rev-parse --show-toplevel)"
# shellcheck source=/dev/null
source <(tr -d '\r' < deploy/prod/config.sh)
QUIEN="$(git config user.name || echo desconocido)"

en_servidor() {
  local args
  args="$(printf '%q ' "$@")"
  tr -d '\r' < deploy/prod/remote.sh | ssh "$HOST" "bash -s -- $args"
}

if [ "$MODO" = volver ]; then
  [ "$CONFIRMADO" = 1 ] || morir "para volver atrás hay que agregar --publicar"
  [ -n "$SERVICIO" ] || { [ "$(wc -w <<< "$SERVICIOS")" = 1 ] && SERVICIO="$SERVICIOS"; } || morir "decí cuál: --servicio ($SERVICIOS)"
  [[ " $SERVICIOS " == *" $SERVICIO "* ]] || morir "$SERVICIO no es de este repo ($SERVICIOS)"
  en_servidor volver "$APP" "$QUIEN" "$SERVICIO|$(host_de "$SERVICIO")"
  exit 0
fi

# ---------- 1. Que git esté al día: todo commiteado, bajado y subido ----------
RAMA="$(git rev-parse --abbrev-ref HEAD)"
[ "$RAMA" = main ] || morir "estás en la rama '$RAMA'; a producción va solo main"
[ -z "$(git status --porcelain)" ] || { git status --short; morir "hay cambios sin commitear"; }
git fetch --quiet origin main
read -r SIN_SUBIR SIN_BAJAR < <(git rev-list --left-right --count HEAD...origin/main)
[ "$SIN_BAJAR" = 0 ] || morir "hay $SIN_BAJAR commits en GitHub que no tenés: git pull --rebase"
[ "$SIN_SUBIR" = 0 ] || morir "tenés $SIN_SUBIR commits sin subir: git push"
NUEVO="$(git rev-parse HEAD)"

# ---------- 2. Qué hay publicado en cada servicio y cuáles cambian ----------
SALEN=()
AVISOS=""
echo "Nuevo: ${NUEVO:0:7}   Publica: $QUIEN"
for s in $SERVICIOS; do
  read -r imagen publicado < <(ssh "$HOST" "docker inspect $s -f '{{.Image}} {{index .Config.Labels \"rino.commit\"}}'")
  if [ -n "${DESDE[$s]:-}" ]; then
    publicado="${DESDE[$s]}"
  elif [ -z "$publicado" ]; then
    publicado="$(sin_etiqueta "$s" "$imagen")"
    [ -n "$publicado" ] || morir "lo que está publicado en $s no salió de este script.
Averiguá quién lo publicó y con qué commit, y pasalo con --desde $s=<commit>."
  fi
  git cat-file -e "$publicado^{commit}" 2>/dev/null || morir "no tengo el commit publicado en $s ($publicado)"
  publicado="$(git rev-parse "$publicado")"
  git merge-base --is-ancestor "$publicado" "$NUEVO" || morir "$s en producción (${publicado:0:7}) tiene cambios que tu main no tiene"

  cambia=0
  while IFS= read -r archivo; do
    [[ " $(servicios_de "$archivo") " == *" $s "* ]] && cambia=1
    case "$archivo" in
      *.sql | Rino.Model/*) AVISOS+="  - $archivo: si necesita tablas o columnas nuevas, aplicarlas antes. El script no toca la base."$'\n' ;;
      *appsettings*.json | */AppSettings.cs) AVISOS+="  - $archivo: una opción nueva puede necesitar su variable en /opt/rino/compose.yml."$'\n' ;;
    esac
  done < <(git diff --name-only --no-renames "$publicado" "$NUEVO")

  echo
  if [ "$cambia" = 1 ]; then
    echo "$s: SE PUBLICA (hoy en ${publicado:0:7})"
    git log --format='  %h  %an: %s' "$publicado..$NUEVO"
    SALEN+=("$s|$(dockerfile_de "$s")|$(host_de "$s")|$imagen|$(con_copia "$s")")
  else
    echo "$s: sin cambios (en ${publicado:0:7}), no se toca"
  fi
done

if [ -n "$AVISOS" ]; then
  echo
  echo "REVISAR ANTES DE PUBLICAR:"
  printf '%s' "$AVISOS" | sort -u
fi
echo
echo "Últimos despliegues:"
ssh "$HOST" 'tail -5 /opt/rino/releases/deploys.log 2>/dev/null' | sed 's/^/  /' || true

if [ "${#SALEN[@]}" = 0 ]; then
  echo
  echo "No hay nada para publicar."
  exit 0
fi
if [ "$MODO" = plan ]; then
  echo
  echo "Esto fue solo el plan. Para publicar: bash deploy/prod/deploy.sh --publicar"
  exit 0
fi

# ---------- 3. Mandar el commit exacto al servidor y ejecutar ----------
ssh "$HOST" "git init --quiet --bare /opt/rino/git/$APP.git"
git push --quiet "$HOST:/opt/rino/git/$APP.git" "+$NUEVO:refs/heads/prod"
en_servidor "$MODO" "$APP" "$QUIEN" "$NUEVO" "${SALEN[@]}"
