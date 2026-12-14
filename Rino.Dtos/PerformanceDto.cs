using System;
using System.Collections.Generic;

namespace Rino.Dtos
{
    /// <summary>Lo que Analytics sabe de una nota en el período: vistas por canal y segundos de lectura sumados.</summary>
    public class NoteReadingDto
    {
        public ChannelViewsDto Views { get; set; } = new ChannelViewsDto();
        /// <summary>Segundos con la página en pantalla, sumados entre todos los lectores.</summary>
        public double Seconds { get; set; }
    }

    public class NoteReadingReportDto
    {
        /// <summary>"ok", "not_configured" o "error".</summary>
        public string Status { get; set; }
        public string Message { get; set; }
        /// <summary>Zona horaria de la propiedad de Analytics.</summary>
        public string TimeZone { get; set; }
        public Dictionary<int, NoteReadingDto> Notes { get; set; } = new Dictionary<int, NoteReadingDto>();
    }

    /// <summary>Clics desde Google Discover por nota (id).</summary>
    public class NoteClicksDto
    {
        public string Status { get; set; }
        public string Message { get; set; }
        public Dictionary<int, int> Clicks { get; set; } = new Dictionary<int, int>();
    }

    /// <summary>Una nota publicada en el período con lo que se leyó. El admin agrupa por firma.</summary>
    public class PerformanceNoteDto
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public List<string> Authors { get; set; } = new List<string>();
        public List<string> Sections { get; set; } = new List<string>();
        public List<int> SectionIds { get; set; } = new List<int>();
        public DateTime Published { get; set; }
        public ChannelViewsDto Channels { get; set; } = new ChannelViewsDto();
        public int Seconds { get; set; }
        public int Discover { get; set; }
    }

    public class PerformanceDto
    {
        /// <summary>"ok" o "error" (no se pudieron leer las notas).</summary>
        public string Status { get; set; }
        public string Message { get; set; }
        /// <summary>Primer y último día de publicación pedidos (yyyy-MM-dd).</summary>
        public string From { get; set; }
        public string To { get; set; }
        public DateTime FetchedAt { get; set; }
        public string AnalyticsStatus { get; set; }
        public string AnalyticsMessage { get; set; }
        public string DiscoverStatus { get; set; }
        public string DiscoverMessage { get; set; }
        /// <summary>Hay más notas en el período que las que se devuelven.</summary>
        public bool Truncated { get; set; }
        public List<PerformanceNoteDto> Notes { get; set; } = new List<PerformanceNoteDto>();
    }
}
