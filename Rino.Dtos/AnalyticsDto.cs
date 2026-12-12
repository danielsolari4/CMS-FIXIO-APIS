using System;
using System.Collections.Generic;

namespace Rino.Dtos
{
    /// <summary>Una página con lectores en este momento. El tiempo real de Analytics solo informa el título de la página, no su ruta.</summary>
    public class LivePageDto
    {
        /// <summary>Título de la página según Analytics (suele llevar el nombre del sitio al final).</summary>
        public string Title { get; set; }
        public int ActiveUsers { get; set; }
    }

    public class LiveReadersDto
    {
        /// <summary>"ok", "not_configured" (la función está apagada) o "error".</summary>
        public string Status { get; set; }
        public string Message { get; set; }
        /// <summary>Lectores únicos activos en todo el sitio en la ventana pedida.</summary>
        public int TotalActiveUsers { get; set; }
        /// <summary>Ventana en minutos (5 a 30).</summary>
        public int Minutes { get; set; }
        public DateTime FetchedAt { get; set; }
        public bool Stale { get; set; }
        public List<LivePageDto> Rows { get; set; } = new List<LivePageDto>();
    }

    /// <summary>Vistas por canal de llegada. Canales: search (Google búsqueda), social (redes), direct (directo), referral (otros sitios), other.</summary>
    public class ChannelViewsDto
    {
        public int Search { get; set; }
        public int Social { get; set; }
        public int Direct { get; set; }
        public int Referral { get; set; }
        public int Other { get; set; }
        public int Total => Search + Social + Direct + Referral + Other;
    }

    public class NoteSourceDto
    {
        public string Path { get; set; }
        public string Url { get; set; }
        public int? NewsId { get; set; }
        public ChannelViewsDto Views { get; set; } = new ChannelViewsDto();
    }

    /// <summary>De dónde llegan los lectores: reparto de todo el sitio y de las notas más leídas.</summary>
    public class TrafficSourcesDto
    {
        public string Status { get; set; }
        public string Message { get; set; }
        public int Days { get; set; }
        public DateTime FetchedAt { get; set; }
        public bool Stale { get; set; }
        public ChannelViewsDto Site { get; set; } = new ChannelViewsDto();
        public List<NoteSourceDto> Notes { get; set; } = new List<NoteSourceDto>();
    }

    public class HourViewsDto
    {
        /// <summary>0 a 23, en la hora de la propiedad de Analytics (<see cref="ReadingHoursDto.TimeZone"/>).</summary>
        public int Hour { get; set; }
        /// <summary>Vistas de páginas en esa hora, promedio de un día.</summary>
        public int Views { get; set; }
    }

    public class ReadingHoursDto
    {
        public string Status { get; set; }
        public string Message { get; set; }
        public int Days { get; set; }
        public string TimeZone { get; set; }
        public DateTime FetchedAt { get; set; }
        public bool Stale { get; set; }
        /// <summary>Siempre 24 filas, de 0 a 23.</summary>
        public List<HourViewsDto> Hours { get; set; } = new List<HourViewsDto>();
    }
}
