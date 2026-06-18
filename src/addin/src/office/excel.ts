import type { Proposal, ProposalTarget } from '../types';

export interface CapturedSelection {
  workbook: string;
  sheet: string;
  rangeA1: string;
  hasHeaders: boolean;
  values: (string | number | boolean | null)[][];
}

export interface ApproveResult {
  stale: boolean;
  written?: string;
}

export async function captureSelection(): Promise<CapturedSelection> {
  return Excel.run(async (context) => {
    const selected = context.workbook.getSelectedRange();
    selected.load(['address', 'values', 'rowCount', 'columnCount']);
    selected.worksheet.load('name');
    await context.sync();

    // If the user hasn't highlighted a real data region (Excel reports just the
    // active cell as the "selection"), fall back to the sheet's used range so the
    // whole table is ingested rather than a single cell.
    let range = selected;
    if (selected.rowCount === 1 && selected.columnCount === 1) {
      const used = selected.worksheet.getUsedRangeOrNullObject(true);
      used.load(['address', 'values', 'isNullObject']);
      await context.sync();
      if (!used.isNullObject) {
        range = used;
      }
    }

    const rawUrl: string = Office.context.document.url ?? '';
    const workbook = rawUrl.split(/[/\\]/).pop() ?? rawUrl;
    const sheet: string = selected.worksheet.name;
    const addr: string = range.address;
    const rangeA1 = addr.includes('!') ? addr.split('!')[1] : addr;

    const values = (range.values as (string | number | boolean | null)[][]);
    // Heuristic: has headers if every cell in the first row is a non-numeric string
    const firstRow = values[0] ?? [];
    const hasHeaders = firstRow.length > 0 &&
      firstRow.every((v) => typeof v === 'string' && isNaN(Number(v)));

    return { workbook, sheet, rangeA1, hasHeaders, values };
  });
}

export async function approveWrite(proposal: Proposal): Promise<ApproveResult> {
  return Excel.run(async (context) => {
    const sheet = context.workbook.worksheets.getItem(proposal.target.sheet);
    const range = sheet.getRange(proposal.target.cell);
    range.load('values');
    await context.sync();

    const currentValue = String(range.values[0][0] ?? '');
    if (currentValue !== proposal.oldValue) {
      return { stale: true };
    }

    range.values = [[proposal.newValue]];
    range.format.fill.color = '#D9EAD3';
    await context.sync();

    return { stale: false, written: proposal.newValue };
  });
}

export interface JumpOptions {
  rowNumber?: number;
  lastUsedCol?: string;
}

export async function jumpTo(target: ProposalTarget, opts?: JumpOptions): Promise<void> {
  return Excel.run(async (context) => {
    const sheet = context.workbook.worksheets.getItem(target.sheet);
    // Phase 2: if a row number is supplied, select the whole used row A{n}:{lastCol}{n};
    // otherwise select the single target cell (Phase 1 behavior).
    const address = opts?.rowNumber
      ? `A${opts.rowNumber}:${opts.lastUsedCol ?? 'Z'}${opts.rowNumber}`
      : target.cell;
    const range = sheet.getRange(address);
    range.select();
    await context.sync();
  });
}

/**
 * Reads a single working-paper total cell for the tie-out (§4.9). Returns the value as a string,
 * or null if the cell is empty.
 */
export async function captureWpTotal(cellRef: string): Promise<string | null> {
  return Excel.run(async (ctx) => {
    const cell = ctx.workbook.worksheets.getActiveWorksheet().getRange(cellRef);
    cell.load('values');
    await ctx.sync();
    const v = cell.values[0][0];
    return v != null && v !== '' ? String(v) : null;
  });
}
