namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the management sign-in, session, password, credential token reveal, and HTTP Basic password
    /// hash routes.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Authentication

        private void AddAuthenticationSchemas(Dictionary<string, object> schemas)
        {
            if (schemas.TryGetValue("UserMaster", out object user)
                && user is Dictionary<string, object> userSchema
                && userSchema["properties"] is Dictionary<string, object> userProps)
            {
                userProps["HasPassword"] = Prop("boolean", "True when the user has a password and can sign in with POST /login. Read-only; the password hash is never returned.", readOnly: true);
                userProps["MustChangePassword"] = Prop("boolean", "True when the user must change their password (PUT /me/password) before a session can call anything else. Set through the password routes; ignored on user create and update.");
                userProps["PasswordChangedUtc"] = Prop("string", "When the password was last set, reset, or changed.", format: "date-time", nullable: true, readOnly: true);
                userProps["CreatedUtc"] = Prop("string", null, format: "date-time", readOnly: true);
                userProps["LastLoginUtc"] = Prop("string", "When the user last signed in with a password.", format: "date-time", nullable: true, readOnly: true);
            }

            schemas["CredentialRevealResponse"] = Obj(new Dictionary<string, object>
            {
                ["CredentialGUID"] = Prop("string", null, format: "uuid"),
                ["BearerToken"] = Prop("string", "The credential's bearer token in plain text."),
                ["RevealedUtc"] = Prop("string", null, format: "date-time")
            });

            schemas["BasicPasswordHashRequest"] = Obj(new Dictionary<string, object>
            {
                ["Password"] = Prop("string", "Password to hash, 8 to 256 characters.", format: "password")
            }, "Password");

            schemas["BasicPasswordHashResponse"] = Obj(new Dictionary<string, object>
            {
                ["PasswordHash"] = Prop("string", "pbkdf2-sha256$<iterations>$<salt base64>$<hash base64>, for Authentication.Basic.Users[].PasswordHash."),
                ["Algorithm"] = Prop("string", "Always pbkdf2-sha256."),
                ["Iterations"] = Prop("integer", "PBKDF2 iterations used.")
            });

            schemas["SetPasswordRequest"] = Obj(new Dictionary<string, object>
            {
                ["Password"] = Prop("string", "New password, 8 to 256 characters."),
                ["MustChangePassword"] = Prop("boolean", "Require the user to change the password at next sign-in. Default false.")
            }, "Password");

            schemas["PasswordResetResponse"] = Obj(new Dictionary<string, object>
            {
                ["UserGUID"] = Prop("string", null, format: "uuid"),
                ["TemporaryPassword"] = Prop("string", "Random 16-character temporary password. Shown once."),
                ["MustChangePassword"] = Prop("boolean", "Always true.")
            });

            schemas["LoginRequest"] = Obj(new Dictionary<string, object>
            {
                ["Username"] = Prop("string", "Username or email address."),
                ["Password"] = Prop("string", null, format: "password")
            }, "Username", "Password");

            schemas["LoginResponse"] = Obj(new Dictionary<string, object>
            {
                ["Token"] = Prop("string", "Opaque session token (sbs_...). Send it as Authorization: Bearer <token>."),
                ["ExpiresUtc"] = Prop("string", "When the session expires (Management.SessionLifetimeMinutes after sign-in).", format: "date-time"),
                ["MustChangePassword"] = Prop("boolean", "When true, the session may only call GET /me, PUT /me/password, and POST /logout until the password is changed."),
                ["UsingDefaultPassword"] = Prop("boolean", "True when the user signed in with the default administrator password (\"password\"). A suggestion to change it; nothing is blocked."),
                ["User"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/UserMaster" }
            });

            schemas["ChangePasswordRequest"] = Obj(new Dictionary<string, object>
            {
                ["CurrentPassword"] = Prop("string", null, format: "password"),
                ["NewPassword"] = Prop("string", "New password, 8 to 256 characters, different from the current password.", format: "password")
            }, "CurrentPassword", "NewPassword");
        }

        private void AddAuthenticationPaths(Dictionary<string, object> paths, string basePath)
        {
            paths[basePath + "/login"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Session",
                    "Sign in with a password",
                    "Signs in with a username (or email address) and password and returns an opaque session token for Authorization: Bearer. Unauthenticated. "
                        + "The 401 message is the same for an unknown user, a wrong password, and a user without a password. Failed attempts are limited per client address and per username "
                        + "(10 within 5 minutes), after which the route returns 429 with Retry-After.",
                    secured: false,
                    requestSchema: "LoginRequest",
                    successCode: "200",
                    successDescription: "Signed in",
                    successSchema: "LoginResponse",
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Username or Password missing",
                        ["401"] = "The username or password is incorrect",
                        ["403"] = "The user is inactive",
                        ["429"] = "Too many failed attempts; see Retry-After"
                    })
            };

            paths[basePath + "/logout"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Session",
                    "Sign out",
                    "Ends the session whose token is sent. With the admin token or a credential there is no session to end and the route returns 204.",
                    secured: true,
                    requestSchema: null,
                    successCode: "204",
                    successDescription: "Signed out",
                    successSchema: null,
                    errors: new Dictionary<string, string> { ["401"] = "Unauthorized" })
            };

            paths[basePath + "/me/password"] = new Dictionary<string, object>
            {
                ["put"] = Operation(
                    "Session",
                    "Change your own password",
                    "Changes the signed-in user's password and clears MustChangePassword. Session tokens only. The user's other sessions end; this one stays signed in.",
                    secured: true,
                    requestSchema: "ChangePasswordRequest",
                    successCode: "204",
                    successDescription: "Password changed",
                    successSchema: null,
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Missing fields, wrong current password, or the new password does not meet the policy (8 to 256 characters)",
                        ["401"] = "Unauthorized",
                        ["403"] = "Not a session token",
                        ["429"] = "Too many failed attempts; see Retry-After"
                    })
            };

            paths[basePath + "/users/{guid}/password"] = new Dictionary<string, object>
            {
                ["put"] = Operation(
                    "Users",
                    "Set a user's password",
                    "Sets the user's password (administrators only) and ends the user's sessions.",
                    secured: true,
                    requestSchema: "SetPasswordRequest",
                    successCode: "204",
                    successDescription: "Password set",
                    successSchema: null,
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Invalid GUID or the password does not meet the policy (8 to 256 characters)",
                        ["401"] = "Unauthorized",
                        ["403"] = "Not an administrator, a read-only credential, or PasswordChangeRequired",
                        ["404"] = "User not found"
                    },
                    guidParameter: true)
            };

            paths[basePath + "/users/{guid}/password/reset"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Users",
                    "Reset a user's password",
                    "Generates a random 16-character temporary password (administrators only), sets MustChangePassword, and ends the user's sessions. The temporary password is returned once.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Password reset",
                    successSchema: "PasswordResetResponse",
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Invalid GUID",
                        ["401"] = "Unauthorized",
                        ["403"] = "Not an administrator, a read-only credential, or PasswordChangeRequired",
                        ["404"] = "User not found"
                    },
                    guidParameter: true)
            };

            paths[basePath + "/credentials/{guid}/reveal"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Credentials",
                    "Reveal a credential's bearer token",
                    "Returns the credential's bearer token, decrypted from its encrypted copy (administrators only). Every reveal is logged with who revealed which credential. "
                        + "Credentials created before tokens were stored encrypted return 409; regenerate them to get a token that can be revealed.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "The bearer token",
                    successSchema: "CredentialRevealResponse",
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Invalid GUID",
                        ["401"] = "Unauthorized",
                        ["403"] = "Not an administrator, a read-only credential, or PasswordChangeRequired",
                        ["404"] = "Credential not found",
                        ["409"] = "The token cannot be recovered (created before encryption, or the secret encryption key changed)"
                    },
                    guidParameter: true)
            };

            paths[basePath + "/auth/basic/hash"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Endpoints",
                    "Hash a password for HTTP Basic authentication",
                    "Hashes a password with PBKDF2-HMAC-SHA256 and a new random salt for an endpoint's Authentication.Basic.Users[].PasswordHash (7.4.0). "
                        + "Nothing is stored; the password is never logged, and management history masks it. Requires write access.",
                    secured: true,
                    requestSchema: "BasicPasswordHashRequest",
                    successCode: "200",
                    successDescription: "The password hash",
                    successSchema: "BasicPasswordHashResponse",
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Missing body, or the password does not meet the policy (8 to 256 characters)",
                        ["401"] = "Unauthorized",
                        ["403"] = "Read-only credential, or PasswordChangeRequired"
                    })
            };

            if (paths.TryGetValue(basePath + "/me", out object me)
                && me is Dictionary<string, object> meItem
                && meItem.TryGetValue("get", out object meGet)
                && meGet is Dictionary<string, object> meOperation)
            {
                meOperation["description"] = "Get information about the caller: the admin token, or the user behind a credential or sign-in session. "
                    + "A session whose user must change their password may still call this route.";
                if (meOperation["responses"] is Dictionary<string, object> responses
                    && responses["200"] is Dictionary<string, object> ok
                    && ok["content"] is Dictionary<string, object> content
                    && content["application/json"] is Dictionary<string, object> media
                    && media["schema"] is Dictionary<string, object> schema
                    && schema["properties"] is Dictionary<string, object> props)
                {
                    props["hasPassword"] = Prop("boolean", "True when the user can sign in with a password (users only).");
                    props["authMethod"] = new Dictionary<string, object>
                    {
                        ["type"] = "string",
                        ["enum"] = new List<string> { "AdminToken", "Credential", "Session" },
                        ["description"] = "How the caller authenticated."
                    };
                    props["mustChangePassword"] = Prop("boolean", "True when a session must change its password before calling other routes.");
                    props["sessionExpiresUtc"] = Prop("string", "When the session expires (sessions only).", format: "date-time");
                }
            }
        }

        private static Dictionary<string, object> Prop(string type, string description, string format = null, bool nullable = false, bool readOnly = false)
        {
            Dictionary<string, object> prop = new Dictionary<string, object> { ["type"] = type };
            if (!String.IsNullOrEmpty(format)) prop["format"] = format;
            if (!String.IsNullOrEmpty(description)) prop["description"] = description;
            if (nullable) prop["nullable"] = true;
            if (readOnly) prop["readOnly"] = true;
            return prop;
        }

        private static Dictionary<string, object> Obj(Dictionary<string, object> properties, params string[] required)
        {
            Dictionary<string, object> schema = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["properties"] = properties
            };
            if (required != null && required.Length > 0) schema["required"] = new List<string>(required);
            return schema;
        }

        private static Dictionary<string, object> ErrorResponse(string description)
        {
            return new Dictionary<string, object>
            {
                ["description"] = description,
                ["content"] = new Dictionary<string, object>
                {
                    ["application/json"] = new Dictionary<string, object>
                    {
                        ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" }
                    }
                }
            };
        }

        private static Dictionary<string, object> Operation(
            string tag,
            string summary,
            string description,
            bool secured,
            string requestSchema,
            string successCode,
            string successDescription,
            string successSchema,
            Dictionary<string, string> errors,
            bool guidParameter = false)
        {
            Dictionary<string, object> operation = new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["description"] = description
            };

            operation["security"] = secured
                ? new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } }
                : new List<object>();

            if (guidParameter)
            {
                operation["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "guid",
                        ["in"] = "path",
                        ["required"] = true,
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" }
                    }
                };
            }

            if (!String.IsNullOrEmpty(requestSchema))
            {
                operation["requestBody"] = new Dictionary<string, object>
                {
                    ["required"] = true,
                    ["content"] = new Dictionary<string, object>
                    {
                        ["application/json"] = new Dictionary<string, object>
                        {
                            ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + requestSchema }
                        }
                    }
                };
            }

            Dictionary<string, object> responses = new Dictionary<string, object>();
            Dictionary<string, object> success = new Dictionary<string, object> { ["description"] = successDescription };
            if (!String.IsNullOrEmpty(successSchema))
            {
                success["content"] = new Dictionary<string, object>
                {
                    ["application/json"] = new Dictionary<string, object>
                    {
                        ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + successSchema }
                    }
                };
            }

            responses[successCode] = success;
            foreach (KeyValuePair<string, string> error in errors)
                responses[error.Key] = ErrorResponse(error.Value);

            operation["responses"] = responses;
            return operation;
        }

        #endregion
    }
}
