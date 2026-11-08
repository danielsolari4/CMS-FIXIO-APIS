using Rino.Dtos.Interfaces;
using Rino.Dtos.Factories.Html;

namespace Rino.Dtos.Components
{
    /// <summary>Componente "Secciones web" (tipo 15). Ver ComponentInstanceWebSectionsJson.</summary>
    public class ComponentWebSectionsDto : ComponentBaseDto
    {
        public override string GenerateHtml(HtmlBuilder builder, string imageUrl)
        {
            var titleSection = builder.GetParseTitleHtml(this.Badge, "component.badge");
            return builder.Html.ReplaceByHtmlName("titleHtml", titleSection);
        }
    }
}
