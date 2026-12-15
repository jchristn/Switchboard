# Sample script: look up the tenant of an API key.
#
# Requests without a known key are answered with 403 and never reach an origin. The others reach the origin with the
# tenant in X-Tenant. See docs/SCRIPTING.md for everything a script gets and can return.

TENANTS = {"key-of-acme": "acme", "key-of-globex": "globex"}


def process(req):
    tenant = TENANTS.get(req["headers"].get("x-api-key"))
    if tenant is None:
        return {"respond": {"status": 403, "body": {"error": "unknown API key"}}}

    return {
        "identity": tenant,
        "setHeaders": {"X-Tenant": tenant},
        "removeHeaders": ["X-Api-Key"],
    }
