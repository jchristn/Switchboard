// Sample script: hide e-mail addresses in JSON and text responses.
//
// It needs "OnRequest": false and "OnResponse": "Buffered". See docs/SCRIPTING.md for everything a script gets and can
// return.

const EMAIL = /[\w.+-]+@[\w-]+(\.[\w-]+)+/g;

function process(req) {
  if (req.body === null) return null;
  const masked = req.body.replace(EMAIL, '***@***');
  if (masked === req.body) return null;
  return { body: masked, contentType: req.contentType };
}
