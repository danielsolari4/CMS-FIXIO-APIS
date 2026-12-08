---
name: deploy-apis
description: Desplegar las APIs (backendapi y frontendapi) a producción o volver a la versión anterior. Usar SIEMPRE que pidan deployar, desplegar, publicar, subir a producción, hacer rollback o volver atrás una API o el backend.
---

# Desplegar las APIs a producción

`backendapi` (backload.teletica.com, la usa el admin) y `frontendapi` (content.teletica.com, la usa el sitio).
Dos personas despliegan, cada una con su Claude. Para no pisarse, **a producción se llega solo por `deploy/prod/deploy.sh`**,
que toma el commit exacto de `origin/main` y publica solo la API que cambió (las bibliotecas compartidas cambian las dos).

## Prohibido

- Copiar archivos sueltos al servidor o compilar desde `/opt/rino/src/apis`.
- Usar `deploy/deploy.ps1` para producción: es del servidor viejo.
- Saltear un freno del script. Si frena, se arregla la causa y se le avisa a la persona.

## Pasos

1. **Git al día.** `git status`. Si hay cambios, mostrarlos y commitear con permiso. Después `git pull --rebase` y `git push`.
2. **Plan** (no toca nada): `bash deploy/prod/deploy.sh`
3. **Mostrarle a la persona** qué API se publica, qué commits salen y los puntos de "REVISAR ANTES DE PUBLICAR".
   **Esperar un sí explícito.** Un sí anterior no sirve para este despliegue.
4. **Publicar:** `bash deploy/prod/deploy.sh --publicar` (usar un timeout de 10 minutos o segundo plano).
5. **Verificar** el cambio pedido y que el sitio y el admin cargan datos.
6. **Informar** qué salió y los números que imprime al final (502, 500).

## Base de datos y configuración

El script **no toca la base ni `/opt/rino/compose.yml`**. Si el cambio necesita columnas, tablas o variables nuevas, se
aplican antes de publicar y con permiso de la persona.

## Si cambia lo que muestran las páginas del sitio

Publicar una API no borra las páginas guardadas del front. Si el cambio tiene que verse ya en páginas existentes, purgarlas
desde la pantalla de purga del admin.

## Volver atrás

`bash deploy/prod/deploy.sh --volver --publicar --servicio backendapi` (o `frontendapi`), con permiso. Después revertir el
commit en git (`git revert`).

## Si el script frena

| Mensaje | Qué hacer |
| --- | --- |
| hay cambios sin commitear / commits sin bajar o subir | paso 1 |
| lo publicado no salió de este script | preguntar al compañero qué publicó; recién ahí `--desde <servicio>=<commit>` |
| producción tiene cambios que tu main no tiene | alguien publicó algo que no está en `main`: subirlo primero |
| hay otro despliegue en curso | esperar |
| falló la compilación o las pruebas | producción no se tocó; leer el log del release que indica |

## Computadora nueva (una sola vez)

Git Bash, el repo clonado y acceso SSH al servidor con el alias `rino-prod` en `~/.ssh/config` (otro nombre: variable
`RINO_SSH`). Cada persona usa su propia clave.

## Otros servicios

El front y el admin tienen su propio skill en sus repos (`deploy-front`, `deploy-admin`). Si un cambio necesita varios,
publicar **primero las APIs**.
