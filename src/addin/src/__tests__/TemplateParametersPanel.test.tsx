import React from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { TemplateParametersPanel } from '../taskpane/TemplateParametersPanel';
import { useStore } from '../store/useStore';
import type { SourceFile, TemplateBindingSet } from '../types';

jest.mock('../api/client');
import * as client from '../api/client';

const mockGetBindings = client.getBindings as jest.MockedFunction<typeof client.getBindings>;
const mockPutBindings = client.putBindings as jest.MockedFunction<typeof client.putBindings>;

const DATA_FILE_ID = 'aging-1';

function templateFile(id = 'tmpl-1'): SourceFile {
  return {
    id,
    fileName: 'letter_template.docx',
    filePath: `C:/eng/${id}.docx`,
    kind: 'template',
    isStale: false,
    schemaColumns: [],
  };
}

function dataFile(): SourceFile {
  return {
    id: DATA_FILE_ID,
    fileName: 'ar_aging.csv',
    filePath: 'C:/eng/ar_aging.csv',
    kind: 'ledger',
    isStale: false,
    schemaColumns: [],
  };
}

function makeBindings(overrides: Partial<TemplateBindingSet> = {}): TemplateBindingSet {
  return {
    schemaVersion: 2,
    fields: [
      { name: 'AccountName', source: 'unbound' },
      { name: 'Balance',     source: 'unbound' },
      { name: 'LetterDate',  source: 'unbound' },
    ],
    dataSource: null,
    ...overrides,
  };
}

// Bindings where every field has a source AND a data source is set.
function allBoundWithDs(overrides: Partial<TemplateBindingSet> = {}): TemplateBindingSet {
  return {
    schemaVersion: 2,
    fields: [
      { name: 'AccountName', source: 'column', ref: 'account_name' },
      { name: 'Balance',     source: 'const',  value: '100' },
      { name: 'LetterDate',  source: 'today',  offsetDays: 0 },
    ],
    dataSource: { fileId: DATA_FILE_ID, filter: null },
    ...overrides,
  };
}

beforeEach(() => {
  jest.clearAllMocks();
  // Populate the store with a data file so the DataSource dropdown has options.
  useStore.getState().setSourceFiles([templateFile(), dataFile()]);
});

describe('TemplateParametersPanel', () => {
  it('shows loading state while fetching', () => {
    mockGetBindings.mockReturnValue(new Promise(() => {}));
    render(<TemplateParametersPanel file={templateFile()} />);
    expect(screen.getByText(/loading bindings/i)).toBeInTheDocument();
  });

  it('lists all placeholders after load', async () => {
    mockGetBindings.mockResolvedValue(makeBindings());
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => expect(screen.getByTestId('template-params-panel')).toBeInTheDocument());

    expect(screen.getByTestId('field-row-AccountName')).toBeInTheDocument();
    expect(screen.getByTestId('field-row-Balance')).toBeInTheDocument();
    expect(screen.getByTestId('field-row-LetterDate')).toBeInTheDocument();
  });

  it('merges live schemaColumns with stored bindings to surface missing fields', async () => {
    // Stored binding set only has 2 of 3 live placeholders (BalanceAsOfDate missing).
    const partial: TemplateBindingSet = {
      schemaVersion: 2,
      fields: [
        { name: 'AccountName', source: 'column', ref: 'account_name' },
        { name: 'Balance',     source: 'const',  value: '0' },
      ],
      dataSource: null,
    };
    // File reports 3 live placeholders via schemaColumns.
    const fileWithExtraCol: SourceFile = {
      ...templateFile(),
      schemaColumns: [
        { name: 'AccountName', type: 'placeholder' },
        { name: 'Balance',     type: 'placeholder' },
        { name: 'BalanceAsOfDate', type: 'placeholder' },
      ],
    };
    mockGetBindings.mockResolvedValue(partial);
    render(<TemplateParametersPanel file={fileWithExtraCol} />);
    await waitFor(() => screen.getByTestId('template-params-panel'));

    // All three fields should be visible — the panel surfaces the missing one as Unbound.
    expect(screen.getByTestId('field-row-AccountName')).toBeInTheDocument();
    expect(screen.getByTestId('field-row-Balance')).toBeInTheDocument();
    expect(screen.getByTestId('field-row-BalanceAsOfDate')).toBeInTheDocument();

    // Save should be disabled because BalanceAsOfDate is Unbound.
    expect((screen.getByTestId('save-bindings') as HTMLButtonElement).disabled).toBe(true);
  });

  it('disables Save button when any field is unbound', async () => {
    mockGetBindings.mockResolvedValue(makeBindings());
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('save-bindings'));

    const btn = screen.getByTestId('save-bindings') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
    expect(screen.getByTestId('unbound-warning')).toBeInTheDocument();
  });

  it('enables Save button when all fields bound and data source set', async () => {
    mockGetBindings.mockResolvedValue(allBoundWithDs());
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('save-bindings'));

    expect((screen.getByTestId('save-bindings') as HTMLButtonElement).disabled).toBe(false);
    expect(screen.queryByTestId('unbound-warning')).toBeNull();
  });

  it('disables Save when column bindings exist but no data source selected', async () => {
    const noDs: TemplateBindingSet = {
      schemaVersion: 2,
      fields: [
        { name: 'AccountName', source: 'column', ref: 'account_name' },
        { name: 'Balance',     source: 'const',  value: '100' },
        { name: 'LetterDate',  source: 'today',  offsetDays: 0 },
      ],
      dataSource: null,
    };
    mockGetBindings.mockResolvedValue(noDs);
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('save-bindings'));

    expect((screen.getByTestId('save-bindings') as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByTestId('ds-required-warning')).toBeInTheDocument();
  });

  it('shows data source section when column bindings are present', async () => {
    mockGetBindings.mockResolvedValue(allBoundWithDs());
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('datasource-section'));

    expect(screen.getByTestId('ds-file-select')).toBeInTheDocument();
  });

  it('hides data source section when no column bindings', async () => {
    const noColumns: TemplateBindingSet = {
      schemaVersion: 2,
      fields: [
        { name: 'AuditFirmName', source: 'const',  value: 'Test Firm' },
        { name: 'LetterDate',    source: 'today',  offsetDays: 0 },
      ],
      dataSource: null,
    };
    mockGetBindings.mockResolvedValue(noColumns);
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('template-params-panel'));

    expect(screen.queryByTestId('datasource-section')).toBeNull();
  });

  it('shows column dropdown from dataFileColumns prop', async () => {
    mockGetBindings.mockResolvedValue(makeBindings());
    const cols = ['account_name', 'balance', 'ref_no'];
    render(<TemplateParametersPanel file={templateFile()} dataFileColumns={cols} />);
    await waitFor(() => screen.getByTestId('template-params-panel'));

    fireEvent.change(screen.getByTestId('source-AccountName'), { target: { value: 'column' } });

    const colSelect = screen.getByTestId('col-AccountName') as HTMLSelectElement;
    const options = Array.from(colSelect.options).map((o) => o.value).filter(Boolean);
    expect(options).toEqual(expect.arrayContaining(cols));
  });

  it('shows text input instead of dropdown when no dataFileColumns', async () => {
    mockGetBindings.mockResolvedValue(makeBindings());
    render(<TemplateParametersPanel file={templateFile()} dataFileColumns={[]} />);
    await waitFor(() => screen.getByTestId('template-params-panel'));

    fireEvent.change(screen.getByTestId('source-AccountName'), { target: { value: 'column' } });
    expect(screen.getByTestId('col-input-AccountName')).toBeInTheDocument();
  });

  it('calls PUT on save with updated bindings including data source', async () => {
    const initial = makeBindings();
    const saved = allBoundWithDs({
      fields: [
        { name: 'AccountName', source: 'column', ref: 'account_name' },
        { name: 'Balance',     source: 'const',  value: '0' },
        { name: 'LetterDate',  source: 'today',  offsetDays: null },
      ],
    });
    mockGetBindings.mockResolvedValue(initial);
    mockPutBindings.mockResolvedValue(saved);

    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('template-params-panel'));

    // Bind each field.
    fireEvent.change(screen.getByTestId('source-AccountName'), { target: { value: 'column' } });
    fireEvent.change(screen.getByTestId('col-input-AccountName'), { target: { value: 'account_name' } });
    fireEvent.change(screen.getByTestId('source-Balance'), { target: { value: 'const' } });
    fireEvent.change(screen.getByTestId('const-Balance'), { target: { value: '0' } });
    fireEvent.change(screen.getByTestId('source-LetterDate'), { target: { value: 'today' } });

    // Select the data source file.
    fireEvent.change(screen.getByTestId('ds-file-select'), { target: { value: DATA_FILE_ID } });

    await act(async () => { fireEvent.click(screen.getByTestId('save-bindings')); });

    expect(mockPutBindings).toHaveBeenCalledWith('tmpl-1', expect.objectContaining({
      fields: expect.arrayContaining([
        expect.objectContaining({ name: 'AccountName', source: 'column', ref: 'account_name' }),
      ]),
      dataSource: expect.objectContaining({ fileId: DATA_FILE_ID }),
    }));

    await waitFor(() => expect(screen.getByTestId('bindings-saved')).toBeInTheDocument());
  });

  it('shows error on save failure', async () => {
    mockGetBindings.mockResolvedValue(allBoundWithDs());
    mockPutBindings.mockRejectedValue(new Error('Unauthorized'));

    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('save-bindings'));

    await act(async () => { fireEvent.click(screen.getByTestId('save-bindings')); });

    await waitFor(() => expect(screen.getByTestId('bindings-error').textContent).toContain('Unauthorized'));
  });

  it('shows error when getBindings fails', async () => {
    mockGetBindings.mockRejectedValue(new Error('Server error'));
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => expect(screen.getByTestId('bindings-error').textContent).toContain('Server error'));
  });

  it('calls onSaved callback after successful save', async () => {
    mockGetBindings.mockResolvedValue(allBoundWithDs());
    mockPutBindings.mockResolvedValue(allBoundWithDs());

    const onSaved = jest.fn();
    render(<TemplateParametersPanel file={templateFile()} onSaved={onSaved} />);
    await waitFor(() => screen.getByTestId('save-bindings'));

    await act(async () => { fireEvent.click(screen.getByTestId('save-bindings')); });
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
  });

  it('shows ask prompt input when source is ask', async () => {
    mockGetBindings.mockResolvedValue(makeBindings());
    render(<TemplateParametersPanel file={templateFile()} />);
    await waitFor(() => screen.getByTestId('template-params-panel'));

    fireEvent.change(screen.getByTestId('source-AccountName'), { target: { value: 'ask' } });
    expect(screen.getByTestId('ask-prompt-AccountName')).toBeInTheDocument();
  });
});
