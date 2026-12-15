namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Service for generating and serving the gateway's OpenAPI document and Swagger UI. The document follows the running
    /// configuration (7.4.1): <see cref="InvalidateDocument"/> marks it stale, and the next request builds it again.
    /// Thread safe.
    /// </summary>
    public class OpenApiService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Logging module.
        /// </summary>
        public LoggingModule Logging
        {
            get => _Logging;
            set => _Logging = value ?? throw new ArgumentNullException(nameof(Logging));
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[OpenApiService] ";
        private readonly SwitchboardSettings _Settings;
        private LoggingModule _Logging;
        private readonly SwitchboardOpenApiDocumentGenerator _Generator;
        // Guards the cached document and its version. Building holds it, so concurrent requests for a stale document build
        // it once; requests for the proxy never take it.
        private readonly object _DocumentLock = new object();
        private string _CachedDocument = null;
        private long _CachedVersion = -1;
        private long _DocumentVersion = 0;
        // The paths the document and Swagger UI are served on, fixed when the routes are registered.
        private string _DocumentPath = null;
        private string _SwaggerUiPath = null;
        private bool _IsDisposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Switchboard settings.</param>
        /// <param name="logging">Logging module.</param>
        public OpenApiService(SwitchboardSettings settings, LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Generator = new SwitchboardOpenApiDocumentGenerator();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Initialize OpenAPI routes on the webserver.
        /// </summary>
        /// <param name="webserver">Watson webserver instance.</param>
        /// <param name="preflightHandler">Handler used for CORS preflight responses.</param>
        public void InitializeRoutes(Webserver webserver, Func<HttpContextBase, Task> preflightHandler = null)
        {
            if (webserver == null) throw new ArgumentNullException(nameof(webserver));

            if (_Settings.OpenApi == null || !_Settings.OpenApi.Enable)
            {
                _Logging.Debug(_Header + "OpenAPI is disabled, skipping route registration");
                return;
            }

            _Logging.Info(_Header + "initializing OpenAPI routes");

            string documentPath = _Settings.OpenApi.DocumentPath ?? "/openapi.json";
            _DocumentPath = documentPath;
            _SwaggerUiPath = _Settings.OpenApi.EnableSwaggerUi ? _Settings.OpenApi.SwaggerUiPath ?? "/swagger" : null;

            // Pre-generate the OpenAPI document
            GetDocument();

            // Register OpenAPI JSON endpoint
            webserver.Routes.PreAuthentication.Static.Add(
                HttpMethod.GET,
                documentPath,
                OpenApiDocumentHandler,
                openApiMetadata: BuildOpenApiDocumentMetadata());

            if (preflightHandler != null)
            {
                webserver.Routes.PreAuthentication.Static.Add(
                    HttpMethod.OPTIONS,
                    documentPath,
                    preflightHandler,
                    openApiMetadata: BuildPreflightMetadata("OpenAPI document"));
            }

            _Logging.Info(_Header + "OpenAPI document available at " + documentPath);

            // Register Swagger UI endpoint if enabled
            if (_SwaggerUiPath != null)
            {
                string swaggerPath = _SwaggerUiPath;
                webserver.Routes.PreAuthentication.Static.Add(
                    HttpMethod.GET,
                    swaggerPath,
                    SwaggerUiRouteHandler,
                    openApiMetadata: BuildSwaggerUiMetadata());

                if (preflightHandler != null)
                {
                    webserver.Routes.PreAuthentication.Static.Add(
                        HttpMethod.OPTIONS,
                        swaggerPath,
                        preflightHandler,
                        openApiMetadata: BuildPreflightMetadata("Swagger UI"));
                }

                _Logging.Info(_Header + "Swagger UI available at " + swaggerPath);
            }
        }

        /// <summary>
        /// Regenerate the OpenAPI document now. The daemon calls <see cref="InvalidateDocument"/> whenever the running
        /// configuration changes, so this is needed only to have the document built before the next request.
        /// </summary>
        public void RegenerateDocument()
        {
            InvalidateDocument();
            GetDocument();
        }

        /// <summary>
        /// Mark the OpenAPI document stale (7.4.1), so the next request for it builds it from the settings as they are then.
        /// Called by the daemon after every configuration reload that changed something and after a settings update. Cheap:
        /// nothing is built here.
        /// </summary>
        public void InvalidateDocument()
        {
            Interlocked.Increment(ref _DocumentVersion);
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                if (disposing)
                {
                    lock (_DocumentLock)
                    {
                        _CachedDocument = null;
                        _CachedVersion = -1;
                    }
                }

                _IsDisposed = true;
            }
        }

        // The current document, built when none is cached or the cached one is stale. The version is read before building, so
        // a change during the build leaves the result stale and the next request builds again. A build that fails is logged
        // and leaves the previous document in place; null when there is none.
        private string GetDocument()
        {
            lock (_DocumentLock)
            {
                long version = Interlocked.Read(ref _DocumentVersion);
                if (_CachedDocument != null && _CachedVersion == version) return _CachedDocument;

                try
                {
                    _CachedDocument = _Generator.Generate(
                        _Settings,
                        _DocumentPath ?? _Settings.OpenApi.DocumentPath ?? "/openapi.json",
                        _SwaggerUiPath);
                    _CachedVersion = version;
                    _Logging.Debug(_Header + "OpenAPI document generated");
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "failed to generate OpenAPI document"
                        + (_CachedDocument != null ? ", serving the previous one" : "") + ": " + ex.Message);
                }

                return _CachedDocument;
            }
        }

        private OpenApiRouteMetadata BuildOpenApiDocumentMetadata()
        {
            OpenApiRouteMetadata metadata = new OpenApiRouteMetadata();
            metadata.Summary = "Get OpenAPI document";
            metadata.Description = "Returns the generated OpenAPI 3.0 JSON document for the configured Switchboard routes.";
            metadata.Tags = new List<string> { "Documentation" };
            metadata.WithResponse(
                200,
                OpenApiResponseMetadata.Json(
                    "OpenAPI document.",
                    new OpenApiSchemaMetadata
                    {
                        Type = "object"
                    }));
            return metadata;
        }

        private OpenApiRouteMetadata BuildSwaggerUiMetadata()
        {
            OpenApiRouteMetadata metadata = new OpenApiRouteMetadata();
            metadata.Summary = "Get Swagger UI";
            metadata.Description = "Returns the built-in Swagger UI for the configured Switchboard routes.";
            metadata.Tags = new List<string> { "Documentation" };
            metadata.WithResponse(
                200,
                new OpenApiResponseMetadata
                {
                    Description = "Swagger UI HTML.",
                    Content = new Dictionary<string, OpenApiMediaTypeMetadata>
                    {
                        ["text/html"] = new OpenApiMediaTypeMetadata
                        {
                            Schema = new OpenApiSchemaMetadata
                            {
                                Type = "string"
                            }
                        }
                    }
                });
            return metadata;
        }

        private OpenApiRouteMetadata BuildPreflightMetadata(string surfaceName)
        {
            OpenApiRouteMetadata metadata = new OpenApiRouteMetadata();
            metadata.Summary = "CORS preflight for " + surfaceName;
            metadata.Description = "Returns the CORS headers required for browser preflight access to the " + surfaceName + ".";
            metadata.Tags = new List<string> { "Documentation" };
            metadata.WithResponse(
                200,
                new OpenApiResponseMetadata
                {
                    Description = "CORS preflight accepted."
                });
            return metadata;
        }

        private async Task OpenApiDocumentHandler(HttpContextBase ctx)
        {
            try
            {
                string document = GetDocument();

                if (String.IsNullOrEmpty(document))
                {
                    ctx.Response.StatusCode = 500;
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.Send("{\"error\":\"Failed to generate OpenAPI document\"}", ctx.Token).ConfigureAwait(false);
                    return;
                }

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.Headers.Set("Cache-Control", "no-cache, no-store, must-revalidate");
                ctx.Response.Headers.Add("Pragma", "no-cache");
                ctx.Response.Headers.Add("Expires", "0");

                await ctx.Response.Send(document, ctx.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "exception in OpenAPI document handler: " + ex.Message);
                ctx.Response.StatusCode = 500;
                await ctx.Response.Send("{\"error\":\"Internal server error\"}", ctx.Token).ConfigureAwait(false);
            }
        }

        private async Task SwaggerUiRouteHandler(HttpContextBase ctx)
        {
            try
            {
                string html = SwaggerUiHandler.GenerateHtml(_DocumentPath, _Settings.OpenApi.Title);

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers.Set("Cache-Control", "no-cache, no-store, must-revalidate");
                ctx.Response.Headers.Add("Pragma", "no-cache");
                ctx.Response.Headers.Add("Expires", "0");

                await ctx.Response.Send(html, ctx.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "exception in Swagger UI handler: " + ex.Message);
                ctx.Response.StatusCode = 500;
                await ctx.Response.Send("<html><body><h1>Error</h1><p>Failed to load Swagger UI</p></body></html>", ctx.Token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
