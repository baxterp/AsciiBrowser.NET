using Microsoft.AspNetCore.Mvc;

namespace AsciiBrowser.Web.Controllers;

public class HomeController : Controller
{
    public IActionResult Index() => View();
}
