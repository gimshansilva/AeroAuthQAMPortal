using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AeroAuth.Api.Models;
using Microsoft.IdentityModel.Tokens;

namespace AeroAuth.Api.Auth;

public class TokenService(IConfiguration cfg)
{
    public string Create(UserRow u)
    {
        var claims = new List<Claim>
        {
            new("sub", u.UserId.ToString()),
            new("name", u.DisplayName ?? u.IdentityName),
            new("role", u.Role)
        };
        if (u.OrganizationId is int org) claims.Add(new Claim("org", org.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(cfg["Jwt:Key"]!));
        var token = new JwtSecurityToken(
            issuer: cfg["Jwt:Issuer"],
            audience: cfg["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
