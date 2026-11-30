#!/usr/bin/env bash
set -euo pipefail

# Fixed to the disposable database. Standard output carries only the backup.
exec 9>/run/lock/backup-wasabi-piloto.lock
flock -n 9
docker exec -i sqlserver bash -s <<'CONTAINER'
set -euo pipefail
export SQLCMDPASSWORD="${MSSQL_SA_PASSWORD:?}"
work_dir=$(mktemp -d /var/opt/mssql/data/wasabi-piloto.XXXXXXXX)
trap 'rm -f -- "$work_dir/piloto.bak"; rmdir -- "$work_dir"' EXIT
backup_file="$work_dir/piloto.bak"
/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -l 5 -t 60 \
  -v BackupFile="$backup_file" >&2 <<'SQL'
USE master;
GO
IF DB_ID(N'TeleticaPiloto') IS NULL
    THROW 50000, 'Falta la base ficticia TeleticaPiloto.', 1;
GO
USE TeleticaPiloto;
GO
IF NOT EXISTS (
    SELECT 1 FROM dbo.BackupProbe WHERE Id = 1 AND Marker = 'TELETICA-PILOTO-WASABI'
) THROW 50001, 'Falta la fila ficticia de respaldo.', 1;
GO
BACKUP DATABASE TeleticaPiloto TO DISK = N'$(BackupFile)'
    WITH COPY_ONLY, COMPRESSION, CHECKSUM;
GO
SQL
cat -- "$backup_file"
CONTAINER
