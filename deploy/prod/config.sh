# Lo propio de este repo (el resto del despliegue es igual en el del admin).
APP=apis
SERVICIOS="frontendapi backendapi"

# Qué servicios hay que publicar cuando cambia un archivo. Lo que no está listado publica las dos, por las dudas.
servicios_de() {
  case "$1" in
    docs/* | deploy/* | .claude/* | .github/* | tools/* | solr/* | CMS.NewsVersion/* | Rino.CMS/* | *.md | .git* | docker-compose.yml) ;;
    Rino.FrontendApi/*) echo frontendapi ;;
    Rino.BackendApi/*) echo backendapi ;;
    *) echo frontendapi backendapi ;;
  esac
}

dockerfile_de() { case "$1" in frontendapi) echo Rino.FrontendApi/Dockerfile ;; backendapi) echo Rino.BackendApi/Dockerfile ;; esac; }
host_de() { case "$1" in frontendapi) echo content.teletica.com ;; backendapi) echo backload.teletica.com ;; esac; }

# 1 = se prueba una copia aparte antes de publicar. La backendapi no: su tarea de fondo toma trabajos de la base real.
con_copia() { case "$1" in backendapi) echo 0 ;; *) echo 1 ;; esac; }

# Lo publicado antes de existir este script no dice de qué commit salió.
sin_etiqueta() {
  case "$1 $2" in
    "frontendapi sha256:2c082cc653e39f707ee3318f291ced0cfa2767e9e3c95d6117a27ffa78fc80fd") echo b4595d7 ;;
    "backendapi sha256:84317c1ee0466d994367bf0e359e359653519cd8582b78b8bdae895149343d03") echo 1f6168b ;;
  esac
}
