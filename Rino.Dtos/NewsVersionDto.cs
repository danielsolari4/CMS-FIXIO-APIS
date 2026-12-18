using System;
using System.Collections.Generic;

namespace Rino.Dtos
{
    /// <summary>Una fila del historial de una nota (sin el contenido, que se pide aparte).</summary>
    public class NewsVersionRowDto
    {
        public string Id { get; set; }
        public int NewsId { get; set; }
        public string Title { get; set; }
        public string Status { get; set; }
        public string LastModificationUser { get; set; }
        public DateTime LastModificationDate { get; set; }
    }

    public class NewsVersionQueryDto
    {
        public int NewsId { get; set; }
        /// <summary>Palabras que tiene que tener el título (todas).</summary>
        public string Search { get; set; }
        public string Status { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        /// <summary>"Title" o "LastModificationDate".</summary>
        public string Sort { get; set; } = "LastModificationDate";
        public bool Descending { get; set; } = true;
        public int Page { get; set; }
        public int PageSize { get; set; } = 20;
    }

    public class NewsVersionListDto
    {
        public List<NewsVersionRowDto> Rows { get; set; } = new List<NewsVersionRowDto>();
        public long Total { get; set; }
    }

    /// <summary>La nota completa tal como se guardó, en JSON.</summary>
    public class NewsVersionDetailDto
    {
        public string Id { get; set; }
        public int NewsId { get; set; }
        public string Content { get; set; }
    }
}
