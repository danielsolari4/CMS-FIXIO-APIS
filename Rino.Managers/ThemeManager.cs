using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Rino.Dtos;
using Rino.Dtos.Configuration;
using Rino.Managers.Core;
using Rino.Managers.MapperProfiles;
using Rino.Model.NewContext.Entities;
using Rino.Repositories;
using Rino.Utils.Exception;
using Rino.Utils.Solr;
using SolrCore = Rino.Utils.Solr.SolrCore;

namespace Rino.Managers
{
    public interface IThemeManager : IManager<ThemeDto>
    {
        Task<ICollection<ThemeDto>> GetAll();
        Task<ThemeDto> Get();
    }

    public class ThemeManager : BaseManager, IThemeManager
    {
        private readonly IThemeRepository _repository;
        private readonly AppSettings _appSettings;
        private readonly ICacheInvalidationManager _cacheInvalidation;

        public ThemeManager(IThemeRepository repository, AppSettings appSettings, ICacheInvalidationManager cacheInvalidation)
        {
            _repository = repository;
            _appSettings = appSettings;
            _cacheInvalidation = cacheInvalidation;

            var mapperConfig = new AutoMapper.MapperConfiguration(cfg =>
            {
                cfg.ShouldMapMethod = methodInfo => false;
                cfg.AddProfile<ThemeProfile>();
            });

            _Mapper = mapperConfig.CreateMapper();
        }

        public async Task<ThemeDto> Add(ThemeDto entity)
        {
            if (entity == null)
                return null;

            var list = await _repository.GetAll();
            if (list.Any())
            {
                var theme = list.FirstOrDefault();
                if (theme == null) return entity;

                theme.Structure = entity.Structure;
                await _repository.Update(theme);
            }
            else
            {
                await _repository.Add(new Theme
                {
                    Structure = entity.Structure
                });
            }

            await ReindexAndInvalidate();

            return entity;
        }

        // El front lee el tema del setting "Theme" de Solr (core SettingsCore), que se arma desde la
        // tabla Theme en db-data-config.xml. Hay que reimportar el core completo: el delta de
        // SettingsCore solo mira Settings.CacheSolr y no detectaría el cambio de Theme.
        private async Task ReindexAndInvalidate()
        {
            await SolrHelper.DataImportAndWait(SolrCore.SETTINGSCORE, _appSettings.Solr, true);
            _cacheInvalidation.InvalidatePaths(new[] { "/api/site/theme" }, "theme:save");
        }

        public Task<int> Count()
        {
            throw new NotImplementedException();
        }

        public async Task Delete(ThemeDto entity)
        {
            var dtoToDelete = await _repository.GetById(entity.Id);
            await _repository.Delete(dtoToDelete);
            await ReindexAndInvalidate();
        }

        public async Task<ICollection<ThemeDto>> GetAll()
        {
            try
            {
                var themes = new List<ThemeDto>();

                var all = await _repository.GetAll();

                foreach (var item in all)
                {
                    themes.Add(_Mapper.Map<ThemeDto>(item));

                }
                return themes;
            }
            catch (Exception ex)
            {
                return null;
            }
        }

        public async Task<ThemeDto> Get()
        {
            var themes = await _repository.GetAll();
            return themes.Any() ? new ThemeDto { Structure = themes?.FirstOrDefault()?.Structure } : null;
        }

        public Task<ICollection<ThemeDto>> GetAll(int? skip = null, int? take = null)
        {
            throw new NotImplementedException();
        }

        public async Task<ThemeDto> GetById(int id)
        {
            if (id <= 0)
                throw new ArgumentNullException("id");

            var theme = await _repository.GetById(id);

            if (theme != null)
                return _Mapper.Map<ThemeDto>(theme);
            return null;
        }

        public async Task Update(ThemeDto dto)
        {
            if (dto == null)
                throw new EntityException("dto");

            var theme = (await _repository.Get(n => n.Id == dto.Id)).SingleOrDefault();

            if (theme == null)
                throw new ItemNotFoundException("Theme");

            await _repository.Update(theme);
            await ReindexAndInvalidate();
        }
    }
}
