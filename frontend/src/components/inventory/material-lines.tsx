import { Plus, Trash2 } from "lucide-react"
import type { ComponentProps } from "react"
import { FieldControl, TextField, fieldDescription } from "@/components/inventory/field-control"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { OptionPicker } from "@/features/catalogue/option-picker"
import type { MaterialDto } from "@/lib/api/generated/types.gen"

export const maximumStockLines = 100
export type SelectedMaterial = Pick<MaterialDto, "id" | "baseUnitId" | "code" | "name"> & {
  unit: string | null
  precision: number | null
}
export type MaterialLineInput = { material: SelectedMaterial | null; quantity: string; sourceRowReference?: string }

export function materialSelection(row: MaterialDto): SelectedMaterial {
  return { id: row.id, code: row.code, name: row.name, baseUnitId: row.baseUnitId,
    unit: row.unit.symbol, precision: row.quantityPrecision }
}

type LineField = {
  key: string
  line: MaterialLineInput
  onMaterial: (item: SelectedMaterial | null) => void
  quantity: Omit<ComponentProps<typeof TextField>, "id" | "label">
  source?: Omit<ComponentProps<typeof TextField>, "id" | "label">
  materialError?: string
}

export function MaterialLines({ rows, opening, disabled, canSelect = true, onAdd, onRemove }: {
  rows: LineField[]; opening?: boolean; disabled?: boolean; canSelect?: boolean
  onAdd: () => void; onRemove: (index: number) => void
}) {
  const count = new Map<string, number>()
  for (const { line } of rows) {
    if (line.material) count.set(line.material.id, (count.get(line.material.id) ?? 0) + 1)
  }
  return <Card className="min-w-0 gap-2">
    <CardHeader>
      <h2 className="font-semibold">Material lines</h2>
      <p className="text-sm text-muted-foreground">{opening
        ? "Select active materials awaiting opening. Enter zero explicitly when no stock was observed."
        : "Select active materials with approved opening and enter received quantities in their base units."}</p>
    </CardHeader>
    <CardContent className="space-y-3">
      {rows.map(({ key, line, onMaterial, quantity, source, materialError }, index) => {
        const id = `stock-material-${key}`
        const number = index + 1
        const repeated = !!line.material && (count.get(line.material.id) ?? 0) > 1
        const unit = line.material?.unit
        return <fieldset key={key} disabled={disabled} className="min-w-0 space-y-2 border bg-background px-3 pb-3">
          <legend className="px-1 text-xs font-medium text-muted-foreground">Line {number}</legend>
          <div className={opening
            ? "grid min-w-0 grid-cols-1 items-start gap-3 xl:grid-cols-[minmax(0,2fr)_minmax(7rem,1fr)_minmax(0,1fr)_auto]"
            : "grid min-w-0 grid-cols-1 items-start gap-3 lg:grid-cols-[minmax(0,2fr)_minmax(8rem,1fr)_auto]"}>
            <FieldControl id={id} label={`Material ${number}`} required error={materialError}
              description={!opening && repeated ? "Repeated material. This line is posted separately." : undefined}>
              <OptionPicker id={id} label={`Material ${number}`} kind="materials"
                openingStatus={opening ? "pending" : "established"} disabled={disabled || !canSelect}
                value={line.material?.id ?? ""} selectedLabel={line.material ? `${line.material.code} · ${line.material.name}` : undefined}
                onSelect={(row) => onMaterial(row ? materialSelection(row) : null)}
                invalid={!!materialError} describedBy={fieldDescription(id, !opening && repeated ? "Repeated material" : undefined, materialError)}
                renderRecord={(record) => <>{record.code} · {record.name}<span className="block text-xs text-muted-foreground">
                  {record.unit.symbol} · {record.quantityPrecision === 0 ? "Whole numbers" : `Up to ${record.quantityPrecision} decimal places`}
                </span></>} />
            </FieldControl>
            <TextField {...quantity} id={`stock-quantity-${key}`} label={`Quantity ${number}`} required inputMode="decimal"
              autoComplete="off" maxLength={20} description={unit ? `Base unit ${unit}` : undefined} />
            {source && <TextField {...source} id={`stock-source-${key}`} label={`Source row ${number}`} maxLength={128} />}
            <Button type="button" variant="ghost" className="justify-self-start lg:mt-6" disabled={disabled || rows.length === 1}
              onClick={() => onRemove(index)} aria-label={`Remove line ${number}`}>
              <Trash2 aria-hidden="true" /><span className="lg:sr-only">Remove line</span>
            </Button>
          </div>
        </fieldset>
      })}
      <div className="flex flex-wrap items-center gap-3">
        <Button type="button" variant="outline" disabled={disabled || !canSelect || rows.length >= maximumStockLines} onClick={onAdd}>
          <Plus aria-hidden="true" />Add material line
        </Button>
        <span className="text-xs text-muted-foreground">{rows.length} of {maximumStockLines} lines</span>
      </div>
    </CardContent>
  </Card>
}
