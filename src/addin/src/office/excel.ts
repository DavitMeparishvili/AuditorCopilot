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
    const range = context.workbook.getSelectedRange();
    range.load(['address', 'values']);
    range.worksheet.load('name');
    await context.sync();

    const rawUrl: string = Office.context.document.url ?? '';
    const workbook = rawUrl.split(/[/\\]/).pop() ?? rawUrl;
    const sheet: string = range.worksheet.name;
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

export async function jumpTo(target: ProposalTarget): Promise<void> {
  return Excel.run(async (context) => {
    const sheet = context.workbook.worksheets.getItem(target.sheet);
    const range = sheet.getRange(target.cell);
    range.select();
    await context.sync();
  });
}
