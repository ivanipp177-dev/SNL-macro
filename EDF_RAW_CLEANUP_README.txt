EDF RAW cleanup changes

Changes in this archive:
- Removed the experimental glare-suppression checkbox from the left camera panel. The unsuccessful experimental EDF fusion is no longer exposed in the UI.
- Added a cleanup section to the right-side EDF panel with a button and scope radio options.
- Cleanup asks for confirmation and deletes only files matching *.raw under EDF_Stacks; it leaves stack.json manifests and processed EDF result images untouched.
- “В этой сессии” targets the active session folder (or the configured working folder when no session is active).
- “Во всех сессиях” targets EDF_Stacks in sessions belonging to the current operator under the configured session/working folder, including the active session. It does not delete other operators’ data.

Validation: MainWindow.xaml parsed as XML. Build/tests were not run because dotnet is unavailable in the current environment.
