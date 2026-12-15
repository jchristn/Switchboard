import { useId, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { readJsonText, stringifyExact, unfinishedText } from '../../utils/exactJson';

const textOf = (value) => unfinishedText(value) ?? (value === null || value === undefined ? '' : stringifyExact(value, 2));

// Text area for a JSON value (or, with `objectOnly`, a JSON object). Blank is null. Text that is not valid yet is passed
// on as an unfinished value (see exactJson.js), so nothing typed is lost and validation can refuse the save.
export default function JsonField({ id, label, value, onChange, readOnly = false, objectOnly = false, rows = 8, tip, hint, placeholder }) {
  const { t } = useTranslation();
  const ownId = useId();
  const fieldId = id || ownId;
  const errorId = useId();
  const [text, setText] = useState(() => textOf(value));
  const [last, setLast] = useState(value);
  // The value changed outside this field (a reset, another record): show it. Typing keeps the text as typed.
  if (value !== last) {
    setLast(value);
    setText(textOf(value));
  }
  const invalid = unfinishedText(value) !== null;

  return (
    <div className="form-group pol-field">
      {label && (
        <label className="form-label" htmlFor={fieldId} title={tip}>
          {label}
        </label>
      )}
      <textarea
        id={fieldId}
        className={`form-input pol-mono ${invalid ? 'pol-invalid' : ''}`.trim()}
        rows={rows}
        spellCheck={false}
        value={text}
        title={tip}
        placeholder={placeholder}
        disabled={readOnly}
        aria-invalid={invalid}
        aria-describedby={invalid ? errorId : undefined}
        onChange={(e) => {
          const next = readJsonText(e.target.value, objectOnly);
          setText(e.target.value);
          setLast(next);
          onChange(next);
        }}
      />
      {invalid ? (
        <span id={errorId} className="form-hint pol-json-error" role="status">
          {t(objectOnly ? 'apiDocs.notObject' : 'apiDocs.notJson')}
        </span>
      ) : (
        hint && <span className="form-hint pol-hint">{hint}</span>
      )}
    </div>
  );
}

JsonField.propTypes = {
  id: PropTypes.string,
  label: PropTypes.node,
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  objectOnly: PropTypes.bool,
  rows: PropTypes.number,
  tip: PropTypes.string,
  hint: PropTypes.node,
  placeholder: PropTypes.string,
};
