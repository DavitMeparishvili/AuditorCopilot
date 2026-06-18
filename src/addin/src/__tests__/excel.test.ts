import { approveWrite, captureSelection, captureWpTotal, jumpTo } from '../office/excel';
import type { Proposal } from '../types';

const PROPOSAL: Proposal = {
  proposalId: 'p1',
  runId: 'r1',
  action: 'update_cell',
  target: { workbook: 'WP.xlsx', sheet: 'Recon', cell: 'D45' },
  valueKind: 'value',
  oldValue: '5000.00',
  newValue: '4500.00',
  reasoning: 'Bank statement shows 4500',
  citations: [{ kind: 'selection', sheet: 'Recon', cells: 'D45' }],
};

describe('excel.ts — approveWrite', () => {
  beforeEach(() => {
    (global as any).Office = {
      onReady: jest.fn(),
      context: { document: { url: 'C:/work/WP.xlsx' } },
    };
  });

  it('returns { stale: true } when current value differs from old_value', async () => {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const rangeMock = {
      load: jest.fn(),
      values: [['9999.00']],
      format: { fill: { color: '' } },
    };
    const sheetMock = { getRange: jest.fn().mockReturnValue(rangeMock) };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = {
          workbook: { worksheets: { getItem: jest.fn().mockReturnValue(sheetMock) } },
          sync: syncFn,
        };
        return fn(ctx);
      }),
    };

    const result = await approveWrite(PROPOSAL);
    expect(result.stale).toBe(true);
    // No write to values or fill color
    expect(rangeMock.format.fill.color).toBe('');
  });

  it('writes new value, applies tint, and returns { stale: false, written }', async () => {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const rangeMock = {
      load: jest.fn(),
      values: [['5000.00']],
      format: { fill: { color: '' } },
    };
    const sheetMock = { getRange: jest.fn().mockReturnValue(rangeMock) };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = {
          workbook: { worksheets: { getItem: jest.fn().mockReturnValue(sheetMock) } },
          sync: syncFn,
        };
        return fn(ctx);
      }),
    };

    const result = await approveWrite(PROPOSAL);
    expect(result.stale).toBe(false);
    expect(result.written).toBe('4500.00');
    expect((rangeMock.values as unknown[][])[0][0]).toBe('4500.00');
    expect(rangeMock.format.fill.color).toBe('#D9EAD3');
  });
});

describe('excel.ts — captureSelection', () => {
  it('extracts sheet name and range address', async () => {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const worksheetMock = { load: jest.fn(), name: 'Recon' };
    const rangeMock = {
      load: jest.fn(),
      address: 'Recon!A1:D5',
      values: [
        ['date', 'ref', 'vendor', 'amount'],
        ['2024-01-01', 'REF001', 'Vendor A', 1000],
      ],
      worksheet: worksheetMock,
    };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = {
          workbook: { getSelectedRange: jest.fn().mockReturnValue(rangeMock) },
          sync: syncFn,
        };
        return fn(ctx);
      }),
    };
    (global as any).Office = {
      context: { document: { url: 'C:\\work\\WP.xlsx' } },
    };

    const sel = await captureSelection();
    expect(sel.sheet).toBe('Recon');
    expect(sel.rangeA1).toBe('A1:D5');
    expect(sel.workbook).toBe('WP.xlsx');
    expect(sel.hasHeaders).toBe(true);
  });

  it('falls back to the used range when only a single cell is selected', async () => {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const usedRangeMock = {
      load: jest.fn(),
      isNullObject: false,
      address: 'Recon!A1:D5',
      values: [
        ['date', 'ref', 'vendor', 'amount'],
        ['2024-01-01', 'REF001', 'Vendor A', 1000],
      ],
    };
    const worksheetMock = {
      load: jest.fn(),
      name: 'Recon',
      getUsedRangeOrNullObject: jest.fn().mockReturnValue(usedRangeMock),
    };
    const selectedMock = {
      load: jest.fn(),
      address: 'Recon!B2',
      values: [['']],
      rowCount: 1,
      columnCount: 1,
      worksheet: worksheetMock,
    };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = {
          workbook: { getSelectedRange: jest.fn().mockReturnValue(selectedMock) },
          sync: syncFn,
        };
        return fn(ctx);
      }),
    };
    (global as any).Office = {
      context: { document: { url: 'C:\\work\\WP.xlsx' } },
    };

    const sel = await captureSelection();
    expect(worksheetMock.getUsedRangeOrNullObject).toHaveBeenCalled();
    expect(sel.rangeA1).toBe('A1:D5');
    expect(sel.values).toHaveLength(2);
    expect(sel.hasHeaders).toBe(true);
  });
});

describe('excel.ts — jumpTo', () => {
  it('selects the target cell', async () => {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const selectFn = jest.fn();
    const rangeMock = { select: selectFn };
    const sheetMock = { getRange: jest.fn().mockReturnValue(rangeMock) };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = {
          workbook: { worksheets: { getItem: jest.fn().mockReturnValue(sheetMock) } },
          sync: syncFn,
        };
        return fn(ctx);
      }),
    };

    await jumpTo({ workbook: 'WP.xlsx', sheet: 'Recon', cell: 'D45' });
    expect(selectFn).toHaveBeenCalled();
  });

  it('selects the whole row when rowNumber is provided', async () => {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const getRange = jest.fn().mockReturnValue({ select: jest.fn() });
    const sheetMock = { getRange };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = { workbook: { worksheets: { getItem: jest.fn().mockReturnValue(sheetMock) } }, sync: syncFn };
        return fn(ctx);
      }),
    };
    await jumpTo({ workbook: 'WP.xlsx', sheet: 'Recon', cell: 'D45' }, { rowNumber: 47, lastUsedCol: 'F' });
    expect(getRange).toHaveBeenCalledWith('A47:F47');
  });
});

describe('excel.ts — captureWpTotal', () => {
  function mockCell(value: unknown) {
    const syncFn = jest.fn().mockResolvedValue(undefined);
    const rangeMock = { load: jest.fn(), values: [[value]] };
    (global as any).Excel = {
      run: jest.fn().mockImplementation(async (fn: (ctx: unknown) => Promise<unknown>) => {
        const ctx = {
          workbook: { worksheets: { getActiveWorksheet: jest.fn().mockReturnValue({ getRange: jest.fn().mockReturnValue(rangeMock) }) } },
          sync: syncFn,
        };
        return fn(ctx);
      }),
    };
  }

  it('returns the cell value as a string', async () => {
    mockCell(47250);
    expect(await captureWpTotal('D120')).toBe('47250');
  });

  it('returns null for an empty cell', async () => {
    mockCell('');
    expect(await captureWpTotal('D120')).toBeNull();
  });
});
