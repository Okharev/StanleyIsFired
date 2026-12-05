using UnityEngine;
using UnityEngine.SceneManagement;

public class MainMenuScript : MonoBehaviour
{
    public void PlayGame()
    {
        SceneManager.LoadScene("Merge_LD");
    }

    public void QuitGame()
    {
        Application.Quit();
    }
}
