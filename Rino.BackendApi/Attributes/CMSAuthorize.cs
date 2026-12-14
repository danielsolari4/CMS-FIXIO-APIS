using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Rino.Dtos;
using Rino.Managers;
using Rino.Model.NewContext;
using Rino.Model.NewContext.Entities;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace Rino.BackendApi.Attributes
{
    public enum CustomAuthorizationType
    {
        HasAccessToControllerAndAction
    }

    public class HasPermissionRequirement : IAuthorizationRequirement
    {
        public CustomAuthorizationType CustomAuthorizationType { get; set; }
        public HasPermissionRequirement(CustomAuthorizationType customAuthorizationType) => CustomAuthorizationType = customAuthorizationType;
    }

    /// <summary>Solo administradores, sin depender de las acciones cargadas en la base.</summary>
    public class AdministratorRequirement : IAuthorizationRequirement { }

    public class AdministratorHandler : AuthorizationHandler<AdministratorRequirement>
    {
        private readonly ModelContext _dbContext;
        public AdministratorHandler(ModelContext dbContext) => _dbContext = dbContext;

        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdministratorRequirement requirement)
        {
            var userId = context.User.FindAll(ClaimTypes.NameIdentifier)
                .Select(c => int.TryParse(c.Value, out var id) ? id : 0)
                .FirstOrDefault(id => id > 0);

            // Se mira en la base y no en el token: quitar el rol o deshabilitar al usuario corta el acceso enseguida.
            if (await _dbContext.Users.AnyAsync(u => u.Id == userId && u.IsEnabled && !u.IsDeleted
                    && u.UserRoles.Any(r => r.Role.Name == "Administrator")))
                context.Succeed(requirement);
        }
    }

    public class HasPermissionsHandler : AuthorizationHandler<HasPermissionRequirement>
    {
        private readonly ModelContext _dbContext;
        private readonly IApplicationUserManager _applicationUserManager;
        private readonly IHttpContextAccessor _httpContextAccessor;
        public HasPermissionsHandler(ModelContext dbContext, IApplicationUserManager applicationUserManager, IHttpContextAccessor httpContextAccessor)
        {
            _dbContext = dbContext;
            _applicationUserManager = applicationUserManager;
            _httpContextAccessor = httpContextAccessor;
        }
        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, HasPermissionRequirement requirement)
        {
            var action = _httpContextAccessor.HttpContext.Request.RouteValues["action"].ToString();
            var controller = _httpContextAccessor.HttpContext.Request.RouteValues["controller"].ToString();

            if (requirement.CustomAuthorizationType == CustomAuthorizationType.HasAccessToControllerAndAction)
            {
                if (context.User.Identity.IsAuthenticated)
                {
                    var loggedUser = GetLoggedUser(context);
                    var user = await _dbContext.Users.FirstOrDefaultAsync(x => x.Id == loggedUser.Id);
                    var hasAccess = await _applicationUserManager.HasAccessToActionAsync(controller, action, loggedUser.RolesInt);
                    if (user == null || !user.IsEnabled || user.IsDeleted || !hasAccess)
                    {
                        context.Fail();
                        return;
                    }
                    else
                    {
                        context.Succeed(requirement);
                        return;
                    }
                }
            }

            context.Fail();
        }

        public LoggedUserDto GetLoggedUser(AuthorizationHandlerContext context)
        {
            if (context.User == null) return null;
            var roles = context.User.Claims.Where(x => x.Type == ClaimTypes.Role)?.ToList();
            var rolesInt = context.User.Claims.Where(x => x.Type == ClaimTypes.UserData)?.FirstOrDefault()?.Value;
            int userId;
            var claimsUserId = context.User.FindAll(ClaimTypes.NameIdentifier).ToList();
            var userIdParsed = int.TryParse(claimsUserId.FirstOrDefault().Value, out userId);
            if (!userIdParsed)
                int.TryParse(claimsUserId[1].Value, out userId);

            return new LoggedUserDto()
            {
                Id = userId,
                Email = context.User.Claims.Where(x => x.Type == ClaimTypes.Email).FirstOrDefault()?.Value,
                RolesInt = JsonConvert.DeserializeObject<List<int>>(rolesInt),
                Roles = roles.Count > 0 ? roles.Select(x => x.Value).ToList() : new List<string>()
            };
        }
    }
}
