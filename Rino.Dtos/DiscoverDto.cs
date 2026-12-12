using System;
using System.Collections.Generic;

namespace Rino.Dtos
{
    /// <summary>Rendimiento de una página en Google Discover.</summary>
    public class DiscoverRowDto
    {
        /// <summary>URL completa de la página, como la informa Google.</summary>
        public string Url { get; set; }
        /// <summary>Ruta sin dominio, para mostrar cuando la página no es una nota.</summary>
        public string Path { get; set; }
        /// <summary>Id de la nota si la URL es de una nota (/seccion/titulo_123). Null en etiquetas, autores, multimedia, etc.</summary>
        public int? NewsId { get; set; }
        public int Clicks { get; set; }
        public int Impressions { get; set; }
        /// <summary>0 a 1 (0.038 = 3,8%).</summary>
        public double Ctr { get; set; }
    }

    public class DiscoverDto
    {
        /// <summary>"ok", "not_configured" (la función está apagada) o "error".</summary>
        public string Status { get; set; }
        /// <summary>Motivo cuando Status es "error" (sin datos sensibles).</summary>
        public string Message { get; set; }
        public int Days { get; set; }
        public string StartDate { get; set; }
        public string EndDate { get; set; }
        public DateTime FetchedAt { get; set; }
        /// <summary>Primer día con datos todavía preliminares (Google los termina de procesar 2 o 3 días después).</summary>
        public string FirstIncompleteDate { get; set; }
        /// <summary>La última consulta falló y se devuelve lo último que se había leído bien.</summary>
        public bool Stale { get; set; }
        public List<DiscoverRowDto> Rows { get; set; } = new List<DiscoverRowDto>();
    }

    /// <summary>Un día de la evolución de una página en Discover.</summary>
    public class DiscoverDayDto
    {
        /// <summary>yyyy-MM-dd, en la hora que usa Search Console (Pacífico).</summary>
        public string Date { get; set; }
        public int Clicks { get; set; }
        public int Impressions { get; set; }
    }

    /// <summary>Evolución día a día de una página en Discover.</summary>
    public class DiscoverDailyDto
    {
        /// <summary>"ok", "not_configured" o "error".</summary>
        public string Status { get; set; }
        public string Message { get; set; }
        public string Url { get; set; }
        public int Days { get; set; }
        public string StartDate { get; set; }
        public string EndDate { get; set; }
        public DateTime FetchedAt { get; set; }
        public string FirstIncompleteDate { get; set; }
        public bool Stale { get; set; }
        /// <summary>Un elemento por día, de más viejo a más nuevo; los días sin datos vienen en cero.</summary>
        public List<DiscoverDayDto> Series { get; set; } = new List<DiscoverDayDto>();
    }

    /// <summary>Una búsqueda de Google que llevó al sitio.</summary>
    public class SearchQueryRowDto
    {
        public string Query { get; set; }
        public int Clicks { get; set; }
        public int Impressions { get; set; }
        /// <summary>0 a 1.</summary>
        public double Ctr { get; set; }
        /// <summary>Posición media en los resultados (1 = primero).</summary>
        public double Position { get; set; }
    }

    public class SearchQueriesDto
    {
        /// <summary>"ok", "not_configured" o "error".</summary>
        public string Status { get; set; }
        public string Message { get; set; }
        public int Days { get; set; }
        public string StartDate { get; set; }
        public string EndDate { get; set; }
        public DateTime FetchedAt { get; set; }
        public string FirstIncompleteDate { get; set; }
        public bool Stale { get; set; }
        public List<SearchQueryRowDto> Rows { get; set; } = new List<SearchQueryRowDto>();
    }
}
