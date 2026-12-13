"""Adapt Dhrystone 2.1 to flat RAM without changing the measured C loop."""
from pathlib import Path
import subprocess

REVISION = "66bb9df1a5dea67f33437b856bf68ae52bd5c90f"
URL = "https://github.com/Keith-S-Thompson/dhrystone.git"


def prepare(folder):
    src = Path(folder) / "dhry"
    if not src.exists():
        subprocess.run(["git", "-c", "core.autocrlf=false", "clone", URL, src], check=True)
        subprocess.run(["git", "-C", src, "checkout", "--detach", REVISION], check=True)
    head = subprocess.check_output(["git", "-C", src, "rev-parse", "HEAD"], text=True).strip()
    if head != REVISION or subprocess.check_output(["git", "-C", src, "status", "--porcelain"]):
        raise ValueError(f"Expected clean Dhrystone checkout at {REVISION}")
    out = Path(folder) / "dhry-port"
    out.mkdir(exist_ok=True)
    original = src / "v2.1"
    header = (original / "dhry.h").read_text(encoding="latin1")
    header = header.replace("#include <stdio.h>", "extern char *strcpy(char *, const char *);\n"
                                                  "extern int strcmp(const char *, const char *);")
    (out / "dhry.h").write_text(header, encoding="latin1")
    (out / "dhry_2.c").write_bytes((original / "dhry_2.c").read_bytes())
    main = (original / "dhry_1.c").read_text(encoding="latin1")
    # Keep the original initialization, two distinct records, timed loop and procedures.
    main = main[:main.index("  printf (")] + """
  Number_Of_Runs = *(volatile unsigned int *)0x81000;
""" + main[main.index("  for (Run_Index"):main.index('  } /* loop "for Run_Index" */')] + """
  }
  {
    volatile unsigned int *r = (volatile unsigned int *)0x80000;
    *r++ = 0x44485259;
    *r++ = Int_Glob; *r++ = Bool_Glob;
    *r++ = Ch_1_Glob; *r++ = Ch_2_Glob;
    *r++ = Arr_1_Glob[8]; *r++ = Arr_2_Glob[8][7];
    *r++ = Ptr_Glob->Ptr_Comp == Next_Ptr_Glob;
    *r++ = Next_Ptr_Glob->Ptr_Comp == Next_Ptr_Glob;
    *r++ = Ptr_Glob->Discr; *r++ = Ptr_Glob->variant.var_1.Enum_Comp;
    *r++ = Ptr_Glob->variant.var_1.Int_Comp;
    *r++ = Next_Ptr_Glob->Discr; *r++ = Next_Ptr_Glob->variant.var_1.Enum_Comp;
    *r++ = Next_Ptr_Glob->variant.var_1.Int_Comp;
    *r++ = Int_1_Loc; *r++ = Int_2_Loc; *r++ = Int_3_Loc; *r++ = Enum_Loc;
    *r++ = strcmp(Ptr_Glob->variant.var_1.Str_Comp, "DHRYSTONE PROGRAM, SOME STRING");
    *r++ = strcmp(Next_Ptr_Glob->variant.var_1.Str_Comp, "DHRYSTONE PROGRAM, SOME STRING");
    *r++ = strcmp(Str_1_Loc, "DHRYSTONE PROGRAM, 1'ST STRING");
    *r++ = strcmp(Str_2_Loc, "DHRYSTONE PROGRAM, 2'ND STRING");
  }
}
""" + main[main.index("Proc_1 (Ptr_Val_Par)"):]
    main = main.replace("main ()", "void guest_main (void)")
    main = main.replace("extern char     *malloc ();", "static Rec_Type records[2];")
    for i in range(2):
        main = main.replace("(Rec_Pointer) malloc (sizeof (Rec_Type))", f"&records[{i}]", 1)
    (out / "dhry_1.c").write_text(main, encoding="latin1")
    return [out / "dhry_1.c", out / "dhry_2.c"], ["-DTIME", "-std=gnu89"]


def validate(words, iterations):
    expected = [0x44485259, 5, 1, 65, 66, 7, iterations + 10, 1, 1,
                0, 2, 17, 0, 1, 18, 5, 13, 7, 1, 0, 0, 0, 0]
    if list(words[:len(expected)]) != expected:
        raise ValueError(f"Dhrystone results {words}, expected {expected}")
