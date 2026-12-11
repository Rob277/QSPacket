# Proposal: normalise line endings with .gitattributes

Status: **proposal only**. This change belongs on `main`, as its own commit,
with the reviewer's OK. It is deliberately not made on `ui/visual-appeal`:
a renormalising commit touches most of the tree, and the redesign diff
underneath it would become unreadable.

## The problem

`.gitattributes` currently says `* -text`. Git stores every file byte for byte
and converts nothing. That was a good stopgap: a tool that wrote LF into a CRLF
file could no longer rewrite the whole file without the change showing.

The cost is that line endings are not decided by the repository. A file keeps
whatever the last tool wrote. Some files are CRLF, most are LF, and a
checkout on Linux and one on Windows can differ. A pull request can then show a
whole-file diff for a one-line change.

## The proposal

Replace `* -text` with the lines below, keeping the existing binary rules.

```gitattributes
# Unknown file types are still stored as they are, so new formats are safe by
# default. The lines below override this for the types the project owns.
* -text

# Source, configuration and documentation are stored LF, whatever the
# checkout does. This is what the repository already holds for these files.
*.cs        text eol=lf
*.axaml     text eol=lf
*.xaml      text eol=lf
*.csproj    text eol=lf
*.props     text eol=lf
*.targets   text eol=lf
*.sln       text eol=lf
*.json      text eol=lf
*.md        text eol=lf
*.yml       text eol=lf
*.yaml      text eol=lf
*.sh        text eol=lf
*.py        text eol=lf

# Scripts that Windows runs directly keep CRLF. cmd.exe and some PowerShell
# hosts are happier with it, and these files are few.
*.cmd       text eol=crlf
*.bat       text eol=crlf
*.ps1       text eol=crlf
```

## How to land it

1. On `main`, replace the `* -text` block with the lines above. Commit on its
   own, with no other change.
2. Then run `git add --renormalize .` and commit the result as a second commit,
   named as a line-ending change only. It should touch only files that were
   CRLF before.
3. Check that `git diff --stat` for the second commit lists no file whose
   content changed. If it does, stop: the rule set is wrong for that type.

Do not squash the two commits. The first is the policy; the second is the
mechanical result, and a reviewer needs to see the second is mechanical.

## Why not now

`ui/visual-appeal` already carries a large redesign diff. A renormalise on top
of it would bury every real change in whitespace. The policy can wait for
`main` and then reach this branch by a merge.
