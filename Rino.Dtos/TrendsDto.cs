using System;
using System.Collections.Generic;

namespace Rino.Dtos
{
    /// <summary>Una búsqueda en tendencia de Google Trends.</summary>
    public class TrendItemDto
    {
        public string Title { get; set; }
        /// <summary>Volumen como lo muestra Google ("1K+"). Vacío si no viene.</summary>
        public string Traffic { get; set; }
        /// <summary>Volumen como número (1000), para pintar por intensidad.</summary>
        public int TrafficValue { get; set; }
        /// <summary>Subida respecto a lo normal, en % (800 = +800%). Solo en la lista completa.</summary>
        public int? IncreasePercent { get; set; }
        /// <summary>True si sigue en alza. Null si la fuente no lo informa (RSS).</summary>
        public bool? Active { get; set; }
        public DateTime? PublishedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        /// <summary>Categoría de Google en inglés ("Sports"); el admin la traduce.</summary>
        public string Category { get; set; }
        /// <summary>Enlace para ver la búsqueda en Google Trends.</summary>
        public string Url { get; set; }
        public List<TrendNewsDto> News { get; set; } = new List<TrendNewsDto>();
    }

    public class TrendNewsDto
    {
        public string Title { get; set; }
        public string Url { get; set; }
        public string Source { get; set; }
    }

    public class TrendsDto
    {
        public string Geo { get; set; }
        /// <summary>"serpapi" (lista completa) o "rss" (respaldo, solo 10).</summary>
        public string Source { get; set; }
        public List<TrendItemDto> Items { get; set; } = new List<TrendItemDto>();
        /// <summary>Momento en que se consultó a Google (UTC).</summary>
        public DateTime FetchedAt { get; set; }
        /// <summary>Próxima actualización programada de la lista completa (UTC). Null si no aplica.</summary>
        public DateTime? NextRefreshAt { get; set; }
        /// <summary>True si la última consulta falló y se devuelve lo último que estaba guardado.</summary>
        public bool Stale { get; set; }
    }
}
