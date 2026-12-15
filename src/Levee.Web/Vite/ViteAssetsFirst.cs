using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;

namespace Levee.Web.Vite;

/// <summary>
/// What a web's pages link, served ahead of the app's whole pipeline: WebApplication routes first, so served from
/// MapLeveeWeb's place a page's route (/{org}/{project}/{mode}) would match an asset, its [Authorize] challenge it and
/// the app's middleware read it as the page. Vite's prefix in Development is Levee's whole; under /dist a file of the build is
/// answered here, and anything else, by MapLeveeWeb's own /dist as routing finds it, before any middleware of the app's.
/// </summary>
internal sealed class ViteAssetsFirst(IWebHostEnvironment environment) : IStartupFilter
{
    private const string Immutable = "public, max-age=31536000, immutable";

    /// <summary>Set by MapLeveeWeb, read as the pipeline is built at start: a host that never maps the web serves none of it.</summary>
    public bool Mapped { get; set; }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        if (Mapped)
        {
            Serve(app);
        }
        next(app);
    };

    private void Serve(IApplicationBuilder app)
    {
        if (environment.IsDevelopment())
        {
            var proxy = app.ApplicationServices.GetRequiredService<ViteProxy>();
            app.Map(ViteLayout.DevBase.TrimEnd('/'), vite =>
            {
                vite.UseWebSockets();
                vite.Run(proxy.ForwardAsync);
            });
            return;
        }
        // A file of the build, answered here; anything else under /dist goes on, to MapLeveeWeb's own /dist, which answers it
        // 404 as routing finds it, or, where the app's own mount is /dist (UsePathBase), to the app.
        var under = ViteLayout.BuildBase.TrimEnd('/');
        var files = Files(environment);
        app.MapWhen(http => files is not null && http.Request.Path.StartsWithSegments(under, out var rest)
            && files.GetFileInfo(rest.Value ?? "") is { Exists: true, IsDirectory: false }, ahead => ahead.Map(under, build => Build(build, environment)));
    }

    private static WithoutManifest? Files(IWebHostEnvironment environment) =>
        ViteLayout.BuildDirectory(environment) is var built && Directory.Exists(built) ? new WithoutManifest(new PhysicalFileProvider(built)) : null;

    /// <summary>The build, served to a request whose path is beneath <c>/dist</c>, as the rest of its path; anything else under it is 404.</summary>
    public static void Build(IApplicationBuilder build, IWebHostEnvironment environment)
    {
        if (Files(environment) is { } files)
        {
            // Vite builds outside MSBuild, so static web assets don't know these. What it copies from public/ is
            // served too, whatever its type, but only assets/ is named for its content.
            build.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = files,
                ContentTypeProvider = new FileExtensionContentTypeProvider(),
                ServeUnknownFileTypes = true,
                OnPrepareResponse = context =>
                {
                    if (context.Context.Request.Path.StartsWithSegments("/" + ViteLayout.Assets))
                    {
                        context.Context.Response.Headers.CacheControl = Immutable;
                    }
                },
            });
        }
        build.Run(NotFound);
    }

    private static Task NotFound(HttpContext http)
    {
        http.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    /// <summary>
    /// The build but .vite/, the manifest, which is the host's to read: judged by the file the provider resolves, not the
    /// request's spelling of it, which a prefix misses (/dist//.vite/..., and .vite. on Windows, which drops the dot).
    /// </summary>
    private sealed class WithoutManifest(PhysicalFileProvider build) : IFileProvider
    {
        private readonly string _manifests = Path.Combine(build.Root, ".vite") + Path.DirectorySeparatorChar;

        public IFileInfo GetFileInfo(string subpath)
        {
            var file = build.GetFileInfo(subpath);
            return file.PhysicalPath is { } path && Path.GetFullPath(path).StartsWith(_manifests, StringComparison.OrdinalIgnoreCase)
                ? new NotFoundFileInfo(subpath)
                : file;
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

        public IChangeToken Watch(string filter) => NullChangeToken.Singleton;
    }
}
