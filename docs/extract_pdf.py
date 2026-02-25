import pdfplumber
import sys

with open(r"D:\C#prj\WindowsFormsApp1\docs\output.txt", "w", encoding="utf-8") as out:
    with pdfplumber.open(r"D:\C#prj\WindowsFormsApp1\docs\电机使用说明书.pdf") as pdf:
        out.write(f"Total pages: {len(pdf.pages)}\n")
        for i, page in enumerate(pdf.pages):
            text = page.extract_text()
            if text:
                out.write(f"\n=== PAGE {i+1} ===\n")
                out.write(text + "\n")
            tables = page.extract_tables()
            for j, table in enumerate(tables):
                out.write(f"\n--- TABLE {j+1} on page {i+1} ---\n")
                for row in table:
                    out.write(str(row) + "\n")

print("Done.")
