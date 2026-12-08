using System.Threading.Tasks;
using BlackHole.Fluent.Helpers;
using BlackHole.Helpers;

namespace BlackHole.Fluent.Models.FileSystem;

public class FileSystemModel
{
	public Task OpenFileInTextEditorAsync(string filePath)
	{
		FileHelpers.OpenFileInTextEditor(filePath);
		return Task.CompletedTask;
	}

	public void OpenFolderInFileExplorer(string dirPath)
	{
		IoHelpers.OpenFolderInFileExplorer(dirPath);
	}
}
