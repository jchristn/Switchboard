import { useState } from 'react';
import PropTypes from 'prop-types';
import { describe, it, expect } from 'vitest';
import { render, screen, within, fireEvent } from '@testing-library/react';
import '../../i18n';
import EndpointDocumentationEditor from './EndpointDocumentationEditor';

const type = (el, value) => fireEvent.change(el, { target: { value } });
const toggle = (name) => fireEvent.click(screen.getByRole('button', { name }));

let current;
function Host({ initial = null, ...props }) {
  const [value, setValue] = useState(initial);
  current = value;
  return <EndpointDocumentationEditor value={value} onChange={setValue} {...props} />;
}
Host.propTypes = { initial: PropTypes.object };

const ROUTES = [{ id: 1, httpMethod: 'GET', urlPattern: '/users/{id}' }];

describe('EndpointDocumentationEditor', () => {
  it('documents a route: summary, parameter, request body with a JSON schema, and a response', () => {
    render(<Host routes={ROUTES} />);
    toggle(/\/users\/\{id\}/);
    type(screen.getByLabelText('Summary'), 'Get a user');
    type(screen.getByLabelText('Operation ID'), 'getUser');
    fireEvent.click(screen.getByLabelText('Deprecated'));

    toggle('Parameters (0)');
    toggle('Add parameter');
    type(screen.getByLabelText('Name'), 'id');
    type(screen.getByLabelText('Location'), 'path');
    toggle('Parameters (1)');

    toggle('Request body (0)');
    fireEvent.click(screen.getByLabelText('The route accepts a request body'));
    toggle('application/json');
    type(screen.getByLabelText('Schema'), 'json');
    type(screen.getByLabelText('JSON schema'), '{ "$ref": "#/components/schemas/User" }');
    type(screen.getByLabelText('Example'), '{ "id": 7 }');
    toggle('Request body (1)');

    toggle('Responses (0)');
    type(screen.getByRole('textbox', { name: 'Add response' }), '404');
    toggle('Add response');

    expect(current).toEqual({
      Routes: {
        GET: {
          '/users/{id}': {
            Summary: 'Get a user',
            OperationId: 'getUser',
            Deprecated: true,
            Parameters: [{ Name: 'id', In: 'path', SchemaType: 'string', Required: true }],
            RequestBody: {
              Required: true,
              Content: { 'application/json': { SchemaType: 'object', Schema: { $ref: '#/components/schemas/User' }, Example: { id: 7 } } },
            },
            Responses: { 404: { Content: {} } },
          },
        },
      },
    });
    expect(screen.getByText('Documented')).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Remove' })[0]);
    expect(current).toBeNull();
  });

  it('keeps unfinished JSON and marks it', () => {
    render(<Host routes={ROUTES} initial={{ Routes: { GET: { '/users/{id}': { RequestBody: { Content: { 'application/json': { Schema: { type: 'object' } } } } } } } }} />);
    toggle(/\/users\/\{id\}/);
    toggle('Request body (1)');
    toggle('application/json');
    type(screen.getByLabelText('JSON schema'), '{ "type": ');
    expect(screen.getByLabelText('JSON schema')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByText('This must be a valid JSON object.')).toBeInTheDocument();
    toggle('Request body (1)');
    toggle('Request body (1)');
    toggle('application/json');
    expect(screen.getByLabelText('JSON schema')).toHaveValue('{ "type": ');
  });

  it('marks an entry without a route and offers no edits when read-only', () => {
    render(<Host readOnly routes={ROUTES} initial={{ Routes: { POST: { '/gone': { Summary: 'Old' } } } }} />);
    const badge = screen.getByText('No matching route');
    expect(badge.getAttribute('title')).toContain('left out');
    toggle(/\/gone/);
    expect(screen.getByLabelText('Summary')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Remove' })).toBeNull();
  });

  it('lets a new endpoint document a method and pattern before the route exists', () => {
    render(<Host canAdd />);
    const add = within(screen.getByTestId('endpoint-documentation'));
    type(add.getByLabelText('Method'), 'POST');
    type(add.getByLabelText('URL Pattern'), '/{*a}/b');
    expect(add.getByRole('button', { name: 'Add' })).toBeDisabled();
    type(add.getByLabelText('URL Pattern'), '/users');
    fireEvent.click(add.getByRole('button', { name: 'Add' }));
    expect(current).toEqual({ Routes: { POST: { '/users': {} } } });
    expect(screen.getByLabelText('Summary')).toBeInTheDocument();
  });
});
