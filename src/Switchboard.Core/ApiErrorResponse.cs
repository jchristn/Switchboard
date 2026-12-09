namespace Switchboard.Core
{
    using System;

    /// <summary>
    /// API error response.
    /// </summary>
    public class ApiErrorResponse
    {
        #region Public-Members

        /// <summary>
        /// Error.
        /// </summary>
        public ApiErrorEnum Error { get; set; } = ApiErrorEnum.AuthenticationFailed;

        /// <summary>
        /// Human-readable message.
        /// </summary>
        public string Message
        {
            get
            {
                switch (Error)
                {
                    case ApiErrorEnum.AuthenticationFailed:
                        return "Your authentication material was not accepted.";
                    case ApiErrorEnum.AuthorizationFailed:
                        return "Your authentication material was accepted, but you are not authorized to perform this request.";
                    case ApiErrorEnum.BadGateway:
                        return "Your request is unable to be serviced as there are no origin servers available.";
                    case ApiErrorEnum.BadRequest:
                        return "We were unable to discern your request.  Please check your URL, query, and request body.";
                    case ApiErrorEnum.Conflict:
                        return "Operation failed as it would create a conflict with an existing resource.";
                    case ApiErrorEnum.DeserializationError:
                        return "Your request body was invalid and could not be deserialized.";
                    case ApiErrorEnum.Forbidden:
                        return "Your request was rejected by an access policy.";
                    case ApiErrorEnum.GatewayTimeout:
                        return "The origin server did not respond in time.";
                    case ApiErrorEnum.ServiceUnavailable:
                        return "The service is temporarily unavailable. Please retry later.";
                    case ApiErrorEnum.Inactive:
                        return "Your account, credentials, or the requested resource are marked as inactive.";
                    case ApiErrorEnum.InternalError:
                        return "An internal error has been encountered.";
                    case ApiErrorEnum.InvalidRange:
                        return "An invalid range has been supplied and cannot be fulfilled.";
                    case ApiErrorEnum.InUse:
                        return "The requested resource is in use.";
                    case ApiErrorEnum.NotEmpty:
                        return "The requested resource is not empty.";
                    case ApiErrorEnum.NotFound:
                        return "The requested resource was not found.";
                    case ApiErrorEnum.PasswordChangeRequired:
                        return "You must change your password before making this request.";
                    case ApiErrorEnum.SettingsFileBlockedHeader:
                        return "The specified blocked header is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SettingsFileDisabled:
                        return "This instance has no settings file, so settings cannot be saved through the API.";
                    case ApiErrorEnum.SettingsFileEndpoint:
                        return "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SettingsFileMapping:
                        return "The specified origin mapping is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SettingsFileOrigin:
                        return "The specified origin is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SettingsFileRewrite:
                        return "The specified URL rewrite is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SettingsFileRoute:
                        return "The specified route is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SettingsFileTcpEndpoint:
                        return "The specified TCP endpoint is hard-coded in the system's configuration file and cannot be edited via the API.";
                    case ApiErrorEnum.SlowDown:
                        return "You have exceeded the allowed request rate. Please slow down and retry.";
                    case ApiErrorEnum.TokenExpired:
                        return "Your token has expired. Please reauthenticate and retry.";
                    case ApiErrorEnum.TooLarge:
                        return "The size of your request exceeds the maximum allowed by this server.";
                    case ApiErrorEnum.UnsupportedHttpVersion:
                        return "The HTTP version of your request is not supported.";

                    default:
                        return "An unknown error code '" + Error.ToString() + "' was encountered.";
                }
            }
        }

        /// <summary>
        /// HTTP status code.
        /// </summary>
        public int StatusCode
        {
            get
            {
                switch (Error)
                {
                    case ApiErrorEnum.AuthenticationFailed:
                        return 401;
                    case ApiErrorEnum.AuthorizationFailed:
                        return 401;
                    case ApiErrorEnum.BadGateway:
                        return 502;
                    case ApiErrorEnum.BadRequest:
                        return 400;
                    case ApiErrorEnum.Conflict:
                        return 409;
                    case ApiErrorEnum.DeserializationError:
                        return 400;
                    case ApiErrorEnum.Forbidden:
                        return 403;
                    case ApiErrorEnum.GatewayTimeout:
                        return 504;
                    case ApiErrorEnum.ServiceUnavailable:
                        return 503;
                    case ApiErrorEnum.Inactive:
                        return 401;
                    case ApiErrorEnum.InternalError:
                        return 500;
                    case ApiErrorEnum.InvalidRange:
                        return 400;
                    case ApiErrorEnum.InUse:
                        return 409;
                    case ApiErrorEnum.NotEmpty:
                        return 400;
                    case ApiErrorEnum.NotFound:
                        return 404;
                    case ApiErrorEnum.PasswordChangeRequired:
                        return 403;
                    case ApiErrorEnum.SettingsFileBlockedHeader:
                    case ApiErrorEnum.SettingsFileDisabled:
                    case ApiErrorEnum.SettingsFileEndpoint:
                    case ApiErrorEnum.SettingsFileMapping:
                    case ApiErrorEnum.SettingsFileOrigin:
                    case ApiErrorEnum.SettingsFileRewrite:
                    case ApiErrorEnum.SettingsFileRoute:
                    case ApiErrorEnum.SettingsFileTcpEndpoint:
                        return 409;
                    case ApiErrorEnum.SlowDown:
                        return 429;
                    case ApiErrorEnum.TokenExpired:
                        return 401;
                    case ApiErrorEnum.TooLarge:
                        return 413;
                    case ApiErrorEnum.UnsupportedHttpVersion:
                        return 505;

                    default:
                        return 500;
                }
            }
        }

        /// <summary>
        /// Additional contextual information.
        /// </summary>
        public object Context { get; set; } = null;

        /// <summary>
        /// Description.
        /// </summary>
        public string Description { get; set; } = null;

        #endregion

        #region Private-Members

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ApiErrorResponse()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="error">Error code.</param>
        /// <param name="context">Context.</param>
        /// <param name="description">Description.</param>
        /// 
        public ApiErrorResponse(ApiErrorEnum error, object context = null, string description = null)
        {
            Error = error;
            Context = context;
            Description = description;
        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
